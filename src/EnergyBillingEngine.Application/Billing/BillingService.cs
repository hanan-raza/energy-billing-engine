using EnergyBillingEngine.Domain;
using Microsoft.Extensions.Logging;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>
/// Bills one contract for one period: split at tariff changes, look up the consumption, price base price and
/// energy per part, add the levies, apply VAT and save the invoice.
/// </summary>
public sealed partial class BillingService(IBillingStore store, IMeterDataSource meterData, ILogger<BillingService> logger)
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
        var energy = request.Consumption switch
        {
            MeterReadings readings => EnergyFromReadings(readings, parts),
            IntervalData => EnergyFromIntervals(
                await meterData.GetQuarterHoursAsync(contract.MarketLocationId, period, cancellationToken), period, parts),
            _ => throw new ArgumentException($"Unknown consumption basis {request.Consumption?.GetType().Name}.", nameof(request)),
        };
        var consumption = energy.Sum(e => e.Kwh);
        var rates = await store.GetLeviesAsync(period, cancellationToken);
        var levies = BusinessRule(() => LevyCalculator.Calculate(period, consumption, rates));

        var invoice = new Invoice(await store.NextInvoiceNumberAsync(cancellationToken), contract, period);
        foreach (var part in parts)
        {
            var tariff = part.Tariff;
            var perDay = new Money(tariff.BasePricePerYear.Amount / BasePriceDaysPerYear, tariff.Currency)
                .Round(Precision.PriceDecimals, MidpointRounding.AwayFromZero);
            invoice.AddLine(InvoiceLineType.BasePrice, $"Base price {tariff.Name}, {Days(part.Period)}", part.Days, "days", perDay);

            foreach (var line in energy.Where(e => e.Part == part))
            {
                invoice.AddLine(InvoiceLineType.Energy, $"{line.Label} {tariff.Name}, {Days(part.Period)}", line.Kwh, "kWh", line.Price);
            }
        }

        foreach (var levy in levies)
        {
            invoice.AddLine(InvoiceLineType.Levy, $"{LevyName(levy.Type)}, {Days(levy.Period)}", levy.QuantityKwh, "kWh", levy.RatePerKwh);
        }

        invoice.ApplyVat(contract.VatRate);
        await store.AddInvoiceAsync(invoice, cancellationToken);

        LogBilled(invoice.InvoiceNumber, contract.ContractNumber, period.Start, period.End, consumption, invoice.GrossTotal.Amount, invoice.Currency);
        return invoice;
    }

    private static List<EnergyLine> EnergyFromReadings(MeterReadings readings, IReadOnlyList<TariffPeriod> parts)
    {
        var consumption = readings.EndReadingKwh - readings.StartReadingKwh;
        if (consumption < 0)
        {
            throw new BillingException(
                $"The end reading {readings.EndReadingKwh} is below the start reading {readings.StartReadingKwh}; meter changes are not supported.");
        }

        if (parts.FirstOrDefault(p => p.Tariff.TimeOfUseBands.Count > 0) is { } banded)
        {
            throw new BillingException($"Tariff {banded.Tariff.Name} has time-of-use bands; a single reading pair cannot tell when energy was used. Bill it with interval data.");
        }

        var shares = BusinessRule(() => ProRata.Distribute(consumption, [.. parts.Select(p => p.Days)], Precision.QuantityDecimals));
        return [.. parts.Select((part, i) => new EnergyLine(part, "Energy", shares[i], part.Tariff.EnergyPricePerKwh))];
    }

    private static List<EnergyLine> EnergyFromIntervals(IReadOnlyList<QuarterHourValue> values, BillingPeriod period, IReadOnlyList<TariffPeriod> parts)
    {
        EnsureComplete(values, period);

        var lines = new List<EnergyLine>();
        foreach (var part in parts)
        {
            var inPart = values.Where(v => v.Start >= part.Start && v.Start < part.End);

            // Bands are in German wall-clock time; on the 25-hour day both 02:00 hours get the night price.
            var byBand = inPart
                .GroupBy(v => BandAt(part.Tariff, v.Start))
                .Select(g => (Band: g.Key, Kwh: g.Sum(v => v.EnergyKwh)))
                .ToList();

            foreach (var (band, kwh) in byBand.OrderBy(b => b.Band is null ? -1 : part.Tariff.TimeOfUseBands.ToList().IndexOf(b.Band)))
            {
                lines.Add(band is null
                    ? new EnergyLine(part, "Energy", kwh, part.Tariff.EnergyPricePerKwh)
                    : new EnergyLine(part, $"Energy {band.Name}", kwh, band.EnergyPricePerKwh));
            }
        }

        return lines;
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

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Billed invoice {InvoiceNumber} for contract {ContractNumber}, {PeriodStart} to {PeriodEnd}: {ConsumptionKwh} kWh, {GrossTotal} {Currency} gross")]
    private partial void LogBilled(string invoiceNumber, string contractNumber, DateOnly periodStart, DateOnly periodEnd, decimal consumptionKwh, decimal grossTotal, string currency);

    private sealed record EnergyLine(TariffPeriod Part, string Label, decimal Kwh, Money Price);
}
