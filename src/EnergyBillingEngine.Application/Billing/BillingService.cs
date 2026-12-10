using EnergyBillingEngine.Domain;
using Microsoft.Extensions.Logging;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>
/// Bills one contract for one period: split at tariff changes, look up the consumption, price base price and
/// energy per part, add the levies, apply VAT and save the invoice.
/// </summary>
public sealed partial class BillingService(
    IBillingStore store, IMeterDataSource meterData, ISpotPriceSource spotPrices, TimeProvider time, ILogger<BillingService> logger)
{
    /// <summary>
    /// The yearly base price is charged at 1/365 per day, also in leap years. A fixed divisor keeps the daily price
    /// the same all year, so a customer can check it, at the cost of one extra day's charge in a leap year.
    /// </summary>
    public const int BasePriceDaysPerYear = 365;

    private static readonly TimeSpan QuarterHour = TimeSpan.FromMinutes(15);

    /// <summary>Creates, saves and returns the invoice.</summary>
    /// <exception cref="BillingException">The contract is unknown, does not supply in the period, is already billed, or the data is incomplete.</exception>
    public async Task<Invoice> BillAsync(BillingRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var contract = await store.FindContractAsync(request.ContractNumber, cancellationToken)
            ?? throw new BillingException($"Contract {request.ContractNumber} does not exist.");
        var period = contract.SuppliedDaysOf(request.Period)
            ?? throw new BillingException($"Contract {contract.ContractNumber} does not supply between {request.Period.Start:yyyy-MM-dd} and {request.Period.End:yyyy-MM-dd}.");
        if (await store.IsBilledAsync(contract, period, cancellationToken))
        {
            // A second invoice would charge the same days twice; corrections go through cancellation (Storno).
            throw new BillingException($"Contract {contract.ContractNumber} is already billed for a day between {period.Start:yyyy-MM-dd} and {period.End:yyyy-MM-dd}.");
        }

        var parts = BusinessRule(() => PeriodSplitter.Split(period, contract.TariffHistory));
        IReadOnlyList<QuarterHourValue> values = request.Consumption is IntervalData
            ? await meterData.GetQuarterHoursAsync(contract.MarketLocationId, period, cancellationToken)
            : [];
        var (invoice, consumptionKwh) = await PriceAsync(
            contract, period, parts, request.Consumption, values, store.NextInvoiceNumberAsync, cancellationToken);
        invoice.Issue(GermanCalendar.DayOf(time.GetUtcNow()));
        await store.AddInvoiceAsync(invoice, cancellationToken);

        LogBilled(invoice.InvoiceNumber, contract.ContractNumber, period.Start, period.End, consumptionKwh, invoice.GrossTotal.Amount, invoice.Currency);
        return invoice;
    }

    /// <summary>
    /// Compares what each contract of a customer costs in <paramref name="period"/> on its fixed tariffs with what it
    /// would cost on the dynamic tariff <paramref name="dynamicTariffId"/>, from the same 15-minute values. Nothing is saved.
    /// </summary>
    /// <returns>The comparison, or <c>null</c> if there is no customer with this key.</returns>
    /// <exception cref="BillingException">
    /// The tariff is unknown or not dynamic, no contract supplies in the period, a contract is dynamic already, or the data is incomplete.
    /// </exception>
    public async Task<TariffComparison?> CompareTariffsAsync(
        Guid customerId, BillingPeriod period, Guid dynamicTariffId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(period);
        if (await store.FindCustomerAsync(customerId, cancellationToken) is null)
        {
            return null;
        }

        var dynamic = await store.FindTariffAsync(dynamicTariffId, cancellationToken);
        if (dynamic is not { Type: TariffType.Dynamic })
        {
            throw new BillingException(dynamic is null ? $"Tariff {dynamicTariffId} does not exist." : $"Tariff {dynamic.Name} is not dynamic.");
        }

        var contracts = new List<ContractComparison>();
        foreach (var contract in await store.GetContractsAsync(customerId, cancellationToken))
        {
            if (contract.SuppliedDaysOf(period) is not { } supplied)
            {
                continue;
            }

            var fixedParts = BusinessRule(() => PeriodSplitter.Split(supplied, contract.TariffHistory));
            if (fixedParts.FirstOrDefault(p => p.Tariff.Type == TariffType.Dynamic) is { } already)
            {
                throw new BillingException($"Contract {contract.ContractNumber} is on the dynamic tariff {already.Tariff.Name} already; there is no fixed tariff to compare.");
            }

            // The alternative is the dynamic tariff on every supplied day. Contract, days, 15-minute values, levies and
            // VAT stay the same, so the difference between the two totals is the tariff alone.
            var dynamicParts = PeriodSplitter.Split(supplied, [new TariffChange(supplied.Start, dynamic)]);
            var values = await meterData.GetQuarterHoursAsync(contract.MarketLocationId, supplied, cancellationToken);
            var (onFixed, consumptionKwh) = await PriceAsync(
                contract, supplied, fixedParts, IntervalData.Instance, values, ComparisonNumber, cancellationToken);
            var (onDynamic, _) = await PriceAsync(
                contract, supplied, dynamicParts, IntervalData.Instance, values, ComparisonNumber, cancellationToken);
            contracts.Add(new ContractComparison(
                contract.ContractNumber, supplied, [.. fixedParts.Select(p => p.Tariff.Name).Distinct()], consumptionKwh,
                onFixed.GrossTotal, onDynamic.GrossTotal));
        }

        if (contracts.Count == 0)
        {
            throw new BillingException($"No contract of the customer supplies between {period.Start:yyyy-MM-dd} and {period.End:yyyy-MM-dd}.");
        }

        LogCompared(customerId, period.Start, period.End, dynamic.Name, contracts.Count);
        return new TariffComparison(period, dynamic.Name, contracts);
    }

    // A comparison prices drafts that are never saved, so it must not draw numbers from the invoice sequence.
    private static Task<string> ComparisonNumber(CancellationToken cancellationToken) => Task.FromResult("COMPARISON");

    /// <summary>
    /// Prices <paramref name="parts"/> of <paramref name="period"/> into a draft invoice with VAT. Billing and the tariff
    /// comparison both go through here, so a comparison total is exactly what the invoice would say.
    /// The invoice number is drawn through <c>nextNumber</c> only once every amount is known, so a refused invoice burns none.
    /// </summary>
    private async Task<(Invoice Invoice, decimal ConsumptionKwh)> PriceAsync(
        Contract contract, BillingPeriod period, IReadOnlyList<TariffPeriod> parts, ConsumptionBasis basis,
        IReadOnlyList<QuarterHourValue> values, Func<CancellationToken, Task<string>> nextNumber, CancellationToken cancellationToken)
    {
        var (energy, consumption) = basis switch
        {
            MeterReadings readings => EnergyFromReadings(readings, period, parts),
            IntervalData => EnergyFromIntervals(
                values,
                parts.Any(p => p.Tariff.Type == TariffType.Dynamic) ? await spotPrices.GetHourlyPricesAsync(period, cancellationToken) : [],
                period,
                parts),
            _ => throw new ArgumentException($"Unknown consumption basis {basis?.GetType().Name}.", nameof(basis)),
        };
        var rates = await store.GetLeviesAsync(period, cancellationToken);
        var levies = BusinessRule(() => LevyCalculator.Calculate(period, consumption.Result, rates));

        var invoice = new Invoice(await nextNumber(cancellationToken), contract, period);
        foreach (var part in parts)
        {
            var tariff = part.Tariff;
            var perDay = BasePricePerDay(tariff);
            invoice.AddLine(
                InvoiceLineType.BasePrice, $"Base price {tariff.Name}, {Days(part.Period)}", part.Days, "days", new Money(perDay.Result, tariff.Currency),
                CalculationNode.Input($"Days {Days(part.Period)}", part.Days, "days"), perDay);

            foreach (var line in energy.Where(e => e.Part == part))
            {
                invoice.AddLine(
                    InvoiceLineType.Energy, $"{line.Label} {tariff.Name}, {Days(part.Period)}", line.Quantity.Result, "kWh", line.Price,
                    line.Quantity,
                    line.PriceTrace ?? CalculationNode.Input($"{line.Label.Replace("Energy", "Energy price", StringComparison.Ordinal)}, {tariff.Name}", line.Price.Amount, $"{line.Price.Currency}/kWh"));
            }
        }

        foreach (var levy in levies)
        {
            var name = LevyName(levy.Type);
            invoice.AddLine(
                InvoiceLineType.Levy, $"{name}, {Days(levy.Period)}", levy.QuantityKwh, "kWh", levy.RatePerKwh,
                ShareOf(consumption, period, levy.Period),
                CalculationNode.Input($"{name} rate", levy.RatePerKwh.Amount, $"{levy.RatePerKwh.Currency}/kWh"));
        }

        invoice.ApplyVat(contract.VatRate);
        return (invoice, consumption.Result);
    }

    /// <summary>Cancels an issued invoice (Storno): saves a credit note that reverses every line, and marks the invoice cancelled.</summary>
    /// <returns>The credit note, or <c>null</c> if there is no invoice with this key.</returns>
    /// <exception cref="InvoiceStatusException">The invoice is a credit note, a draft, or already cancelled.</exception>
    public async Task<Invoice?> CancelAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var invoice = await store.FindInvoiceAsync(invoiceId, cancellationToken);
        if (invoice is null)
        {
            return null;
        }

        // Checked before a number is drawn, so a refused cancellation does not burn one.
        invoice.EnsureCancellable();

        var creditNote = invoice.Cancel(await store.NextInvoiceNumberAsync(cancellationToken), GermanCalendar.DayOf(time.GetUtcNow()));
        await store.SaveCancellationAsync(creditNote, cancellationToken);

        LogCancelled(invoice.InvoiceNumber, creditNote.InvoiceNumber, creditNote.GrossTotal.Amount, creditNote.Currency);
        return creditNote;
    }

    private static CalculationNode BasePricePerDay(Tariff tariff)
    {
        var yearly = CalculationNode.Input($"Base price per year, {tariff.Name}", tariff.BasePricePerYear.Amount, $"{tariff.Currency}/year");
        var days = CalculationNode.Input("Days per year", BasePriceDaysPerYear, "days");
        var perDay = decimal.Round(tariff.BasePricePerYear.Amount / BasePriceDaysPerYear, Precision.PriceDecimals, MidpointRounding.AwayFromZero);
        return CalculationNode.Computed(
            $"Base price per day, {tariff.Name}", perDay, $"{tariff.Currency}/day",
            $"{yearly.Label} ÷ {days.Label}, rounded half away from zero to {Precision.PriceDecimals} decimals", yearly, days);
    }

    private static (List<EnergyLine> Lines, CalculationNode Consumption) EnergyFromReadings(MeterReadings readings, BillingPeriod period, IReadOnlyList<TariffPeriod> parts)
    {
        var consumption = readings.EndReadingKwh - readings.StartReadingKwh;
        if (consumption < 0)
        {
            throw new BillingException(
                $"The end reading {readings.EndReadingKwh} is below the start reading {readings.StartReadingKwh}; meter changes are not supported.");
        }

        if (parts.FirstOrDefault(p => p.Tariff.Type == TariffType.Dynamic) is { } dynamic)
        {
            throw new BillingException($"Tariff {dynamic.Tariff.Name} is dynamic; its price changes every hour, so it is billed with interval data, not with a reading pair.");
        }

        if (parts.FirstOrDefault(p => p.Tariff.TimeOfUseBands.Count > 0) is { } banded)
        {
            throw new BillingException($"Tariff {banded.Tariff.Name} has time-of-use bands; a single reading pair cannot tell when energy was used. Bill it with interval data.");
        }

        var total = CalculationNode.Computed(
            $"Consumption {Days(period)}", consumption, "kWh", "End reading − Start reading",
            CalculationNode.Input($"Start reading {period.Start:yyyy-MM-dd} 00:00", readings.StartReadingKwh, "kWh"),
            CalculationNode.Input($"End reading {period.End:yyyy-MM-dd} 24:00", readings.EndReadingKwh, "kWh"));

        // One reading pair says nothing about when the energy was used, so each tariff part gets its share by days.
        var lines = parts.Select(part => new EnergyLine(part, "Energy", BusinessRule(() => ShareOf(total, period, part.Period)), part.Tariff.EnergyPricePerKwh));
        return ([.. lines], total);
    }

    private static (List<EnergyLine> Lines, CalculationNode Consumption) EnergyFromIntervals(
        IReadOnlyList<QuarterHourValue> values, IReadOnlyList<SpotPrice> prices, BillingPeriod period, IReadOnlyList<TariffPeriod> parts)
    {
        EnsureComplete(values, period);

        var lines = new List<EnergyLine>();
        foreach (var part in parts)
        {
            var inPart = values.Where(v => v.Start >= part.Start && v.Start < part.End);
            if (part.Tariff.Type == TariffType.Dynamic)
            {
                lines.AddRange(DynamicEnergy([.. inPart], prices, part));
                continue;
            }


            // Bands are in German wall-clock time; on the 25-hour day both 02:00 hours get the night price.
            var byBand = inPart
                .GroupBy(v => BandAt(part.Tariff, v.Start))
                .Select(g => (Band: g.Key, Count: g.Count(), Kwh: g.Sum(v => v.EnergyKwh)))
                .ToList();

            foreach (var (band, count, kwh) in byBand.OrderBy(b => b.Band is null ? -1 : part.Tariff.TimeOfUseBands.ToList().IndexOf(b.Band)))
            {
                var where = band is not null
                    ? $" from {band.From:HH\\:mm} to {band.To:HH\\:mm}"
                    : part.Tariff.TimeOfUseBands.Count > 0 ? " outside the time-of-use bands" : string.Empty;

                // The quarter hours themselves stay in meter-data-service, with their status and substitution details.
                var quantity = new CalculationNode(
                    $"Consumption{(band is null ? string.Empty : " " + band.Name)}, {Days(part.Period)}", kwh, "kWh",
                    $"Sum of {count} quarter-hour values from meter-data-service{where}");
                lines.Add(band is null
                    ? new EnergyLine(part, "Energy", quantity, part.Tariff.EnergyPricePerKwh)
                    : new EnergyLine(part, $"Energy {band.Name}", quantity, band.EnergyPricePerKwh));
            }
        }

        // The two lines of a dynamic part bill the same kWh; the consumption counts them once.
        var quantities = lines.Select(l => l.Quantity).Distinct(ReferenceEqualityComparer.Instance).Cast<CalculationNode>().ToList();
        var total = CalculationNode.Computed(
            $"Consumption {Days(period)}", quantities.Sum(q => q.Result), "kWh", "Sum of the energy quantities", [.. quantities]);
        return (lines, total);
    }

    // A dynamic tariff bills two lines: the energy at its volume-weighted average spot price, and the markup on the same kWh.
    // Two lines keep the market price and the supplier's margin apart, as the customer reads them on the bill.
    private static IEnumerable<EnergyLine> DynamicEnergy(IReadOnlyList<QuarterHourValue> values, IReadOnlyList<SpotPrice> prices, TariffPeriod part)
    {
        var tariff = part.Tariff;
        var cost = DynamicTariffCalculator.Calculate(values, prices, tariff.Currency);
        var quantity = new CalculationNode(
            $"Consumption, {Days(part.Period)}", cost.TotalKwh, "kWh", $"Sum of {values.Count} quarter-hour values from meter-data-service");
        var average = cost.Explain($"Average spot price, {Days(part.Period)}", Days(part.Period));
        yield return new EnergyLine(part, "Energy at spot price", quantity, new Money(average.Result, tariff.Currency), average);
        yield return new EnergyLine(
            part, "Markup", quantity, tariff.EnergyPricePerKwh,
            CalculationNode.Input($"Markup per kWh, {tariff.Name}", tariff.EnergyPricePerKwh.Amount, $"{tariff.Currency}/kWh"));
    }

    /// <summary>
    /// The share of <paramref name="total"/> that falls on <paramref name="days"/>, by days, with the same cumulative
    /// rounding as <see cref="ProRata"/>: the running total through the last day minus the running total before the first.
    /// </summary>
    private static CalculationNode ShareOf(CalculationNode total, BillingPeriod period, BillingPeriod days)
    {
        if (days == period)
        {
            return total;
        }

        var before = days.Start.DayNumber - period.Start.DayNumber;
        var after = period.End.DayNumber - days.End.DayNumber;
        var running = ProRata.Cumulative(total.Result, [before, days.Days, after], Precision.QuantityDecimals);
        var periodDays = CalculationNode.Input($"Days {Days(period)}", period.Days, "days");

        CalculationNode Through(DateOnly lastDay, int dayCount, decimal value)
        {
            // The running total through the last day of the period is the total itself.
            if (lastDay == period.End)
            {
                return total;
            }

            var dayNode = CalculationNode.Input($"Days {period.Start:yyyy-MM-dd} to {lastDay:yyyy-MM-dd}", dayCount, "days");
            return CalculationNode.Computed(
                $"Consumption {period.Start:yyyy-MM-dd} to {lastDay:yyyy-MM-dd}", value, "kWh",
                $"{total.Label} × {dayNode.Label} ÷ {periodDays.Label}, rounded half away from zero to {Precision.QuantityDecimals} decimals",
                total, dayNode, periodDays);
        }

        var through = Through(days.End, before + days.Days, running[1]);
        if (before == 0)
        {
            return through;
        }

        var prior = Through(days.Start.AddDays(-1), before, running[0]);
        return CalculationNode.Computed(
            $"Consumption {Days(days)}", running[1] - running[0], "kWh", $"{through.Label} − {prior.Label}", through, prior);
    }

    // An invoice on incomplete data would undercharge silently; meter-data-service fills gaps with substitute values,
    // so a missing quarter hour means the data is not ready to bill.
    private static void EnsureComplete(IReadOnlyList<QuarterHourValue> values, BillingPeriod period)
    {
        var from = GermanCalendar.StartOfDay(period.Start);
        var to = GermanCalendar.StartOfDay(period.End.AddDays(1));
        var seen = new HashSet<DateTimeOffset>();
        foreach (var value in values)
        {
            if (value.Start < from || value.Start >= to || (value.Start - from).Ticks % QuarterHour.Ticks != 0)
            {
                throw new BillingException($"The value at {value.Start:O} is not a quarter hour of the billed days.");
            }

            if (value.EnergyKwh < 0)
            {
                throw new BillingException($"The value at {value.Start:O} is negative; feed-in is billed separately.");
            }

            if (!seen.Add(value.Start))
            {
                throw new BillingException($"There are two values for the quarter hour at {value.Start:O}.");
            }
        }

        var expected = (int)((to - from) / QuarterHour);
        if (seen.Count != expected)
        {
            var firstMissing = from;
            while (seen.Contains(firstMissing))
            {
                firstMissing += QuarterHour;
            }

            throw new BillingException(
                $"{expected - seen.Count} of {expected} quarter hours are missing, the first at {GermanTime(firstMissing):yyyy-MM-dd HH:mm zzz}.");
        }
    }

    private static TimeOfUseBand? BandAt(Tariff tariff, DateTimeOffset start)
    {
        var local = TimeOnly.FromDateTime(GermanTime(start).DateTime);
        return tariff.TimeOfUseBands.FirstOrDefault(b => b.Contains(local));
    }

    private static DateTimeOffset GermanTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, GermanCalendar.TimeZone);

    private static string Days(BillingPeriod period) => $"{period.Start:yyyy-MM-dd} to {period.End:yyyy-MM-dd}";

    private static string LevyName(LevyType type) => type switch
    {
        LevyType.NetworkFee => "Network fee",
        LevyType.ConcessionFee => "Concession fee",
        LevyType.ElectricityTax => "Electricity tax",
        LevyType.ChpSurcharge => "CHP surcharge",
        LevyType.OffshoreGridSurcharge => "Offshore grid surcharge",
        LevyType.EegSurcharge => "EEG surcharge",
        _ => type.ToString(),
    };

    // The domain refuses bad configuration (a gap in the tariff history or the levy rates) with
    // InvalidOperationException or ArgumentException; to the caller it is a reason the contract cannot be billed.
    private static T BusinessRule<T>(Func<T> rule)
    {
        try
        {
            return rule();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new BillingException(ex.Message, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Compared tariffs for customer {CustomerId}, {PeriodStart} to {PeriodEnd}, against {DynamicTariff}: {ContractCount} contracts")]
    private partial void LogCompared(Guid customerId, DateOnly periodStart, DateOnly periodEnd, string dynamicTariff, int contractCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cancelled invoice {InvoiceNumber} with credit note {CreditNoteNumber}: {GrossTotal} {Currency} gross")]
    private partial void LogCancelled(string invoiceNumber, string creditNoteNumber, decimal grossTotal, string currency);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Billed invoice {InvoiceNumber} for contract {ContractNumber}, {PeriodStart} to {PeriodEnd}: {ConsumptionKwh} kWh, {GrossTotal} {Currency} gross")]
    private partial void LogBilled(string invoiceNumber, string contractNumber, DateOnly periodStart, DateOnly periodEnd, decimal consumptionKwh, decimal grossTotal, string currency);

    private sealed record EnergyLine(TariffPeriod Part, string Label, CalculationNode Quantity, Money Price, CalculationNode? PriceTrace = null);
}
