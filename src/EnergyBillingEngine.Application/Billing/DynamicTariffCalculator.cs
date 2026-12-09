using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>
/// Prices 15-minute consumption with hourly spot prices: each quarter hour × the spot price of the hour it falls in.
/// </summary>
/// <remarks>
/// The invoice shows one line "kWh × average spot price", so the result also carries the volume-weighted average
/// price, rounded to <see cref="Precision.PriceDecimals"/> decimals. Billing the total kWh at that rounded average can
/// differ from the exact sum by at most kWh × 0.0000005 EUR (0.05 ct for 1,000 kWh), so the cents almost never move,
/// and the line still multiplies out the way a customer checks it.
/// </remarks>
public static class DynamicTariffCalculator
{
    /// <summary>Prices <paramref name="values"/> with <paramref name="prices"/>.</summary>
    /// <exception cref="BillingException">A quarter hour has no spot price, or an hour has two.</exception>
    public static DynamicEnergyCost Calculate(IEnumerable<QuarterHourValue> values, IEnumerable<SpotPrice> prices, string currency = Money.Euro)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(prices);

        var byHour = new Dictionary<DateTimeOffset, SpotPrice>();
        foreach (var price in prices)
        {
            if (!byHour.TryAdd(price.HourStart.ToUniversalTime(), price))
            {
                throw new BillingException($"There are two spot prices for the hour at {price.HourStart:O}.");
            }
        }

        var days = new SortedDictionary<DateOnly, (decimal Kwh, decimal Cost, int Count)>();
        foreach (var value in values)
        {
            // German hours start on full UTC hours (the offsets are +01:00 and +02:00), so the hour is the UTC hour.
            var utc = value.Start.ToUniversalTime();
            var hour = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
            if (!byHour.TryGetValue(hour, out var price))
            {
                throw new BillingException($"There is no spot price for the hour of the quarter hour at {value.Start:O}.");
            }

            var day = GermanCalendar.DayOf(value.Start);
            var (kwh, cost, count) = days.GetValueOrDefault(day);
            days[day] = (kwh + value.EnergyKwh, cost + (value.EnergyKwh * price.EurPerKwh), count + 1);
        }

        return new DynamicEnergyCost(
            [.. days.Select(d => new DynamicEnergyDay(d.Key, d.Value.Count, d.Value.Kwh, d.Value.Cost))], currency);
    }
}

/// <summary>The spot-priced energy of a period, per German calendar day.</summary>
public sealed class DynamicEnergyCost
{
    internal DynamicEnergyCost(IReadOnlyList<DynamicEnergyDay> days, string currency)
    {
        Days = days;
        Currency = currency;
        TotalKwh = days.Sum(d => d.Kwh);
        SpotCost = days.Sum(d => d.SpotCost);
        AverageSpotPricePerKwh = TotalKwh == 0m
            ? 0m
            : decimal.Round(SpotCost / TotalKwh, Precision.PriceDecimals, MidpointRounding.AwayFromZero);
    }

    /// <summary>Days with consumption, in calendar order.</summary>
    public IReadOnlyList<DynamicEnergyDay> Days { get; }

    /// <summary>Currency of the costs.</summary>
    public string Currency { get; }

    /// <summary>Energy of all quarter hours.</summary>
    public decimal TotalKwh { get; }

    /// <summary>Exact Σ (kWh × spot price) of all quarter hours, not rounded.</summary>
    public decimal SpotCost { get; }

    /// <summary>Spot cost ÷ energy, rounded half away from zero to 6 decimals; 0 without consumption. May be negative.</summary>
    public decimal AverageSpotPricePerKwh { get; }

    /// <summary>How the average price was calculated: per-day spot costs and energy, down to the quarter-hour sums.</summary>
    /// <param name="label">Label of the root node, e.g. "Average spot price, Dynamic".</param>
    /// <param name="periodLabel">The billed days, e.g. "2030-10-01 to 2030-10-31".</param>
    public CalculationNode Explain(string label, string periodLabel)
    {
        var unit = $"{Currency}/kWh";
        var cost = CalculationNode.Computed(
            $"Spot cost {periodLabel}", SpotCost, Currency, "Sum of the daily spot costs",
            [.. Days.Select(d => new CalculationNode(
                $"Spot cost {d.Day:yyyy-MM-dd}", d.SpotCost, Currency,
                $"Sum of {d.QuarterHours} quarter hours × the spot price of their hour (EUR/MWh ÷ 1000)"))]);
        var energy = CalculationNode.Computed(
            $"Consumption {periodLabel}", TotalKwh, "kWh", "Sum of the daily consumption",
            [.. Days.Select(d => new CalculationNode(
                $"Consumption {d.Day:yyyy-MM-dd}", d.Kwh, "kWh", $"Sum of {d.QuarterHours} quarter-hour values from meter-data-service"))]);
        return CalculationNode.Computed(
            label, AverageSpotPricePerKwh, unit,
            $"{cost.Label} ÷ {energy.Label}, rounded half away from zero to {Precision.PriceDecimals} decimals", cost, energy);
    }
}

/// <summary>Spot-priced energy of one German calendar day.</summary>
/// <param name="Day">The day.</param>
/// <param name="QuarterHours">Number of quarter hours (92, 96 or 100 for a full day).</param>
/// <param name="Kwh">Energy of the day.</param>
/// <param name="SpotCost">Exact Σ (kWh × spot price) of the day.</param>
public sealed record DynamicEnergyDay(DateOnly Day, int QuarterHours, decimal Kwh, decimal SpotCost);
