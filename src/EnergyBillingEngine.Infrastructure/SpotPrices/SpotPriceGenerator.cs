using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Infrastructure.SpotPrices;

/// <summary>Settings of the synthetic spot prices (configuration section <c>SpotPrices</c>).</summary>
public sealed class SpotPriceGeneratorOptions
{
    /// <summary>Configuration section the options are read from.</summary>
    public const string Section = "SpotPrices";

    /// <summary>Average level in EUR/MWh before the daily shape and the variation.</summary>
    public decimal BaseEurPerMwh { get; set; } = 85m;

    /// <summary>Largest random deviation per hour in EUR/MWh, up or down.</summary>
    public decimal VariationEurPerMwh { get; set; } = 25m;

    /// <summary>Seed of the variation; the same seed always gives the same prices.</summary>
    public long Seed { get; set; } = 2026;
}

/// <summary>
/// Synthetic day-ahead prices: a base level, a daily shape (cheap nights, a solar dip at noon, an evening peak,
/// cheaper weekends) and a random variation per hour. Not real market data: a stand-in until a market data feed is connected.
/// </summary>
/// <remarks>
/// The variation of an hour depends only on the seed and the hour itself, not on the requested range, so October
/// gets the same prices whether it is billed alone or as part of a year. Prices can be negative, as on the real
/// market when solar and wind supply exceed demand.
/// </remarks>
public sealed class SpotPriceGenerator(SpotPriceGeneratorOptions options)
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>One price per German hour of the days of <paramref name="period"/>: 23, 24 or 25 per day.</summary>
    public IReadOnlyList<SpotPrice> Generate(BillingPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        var prices = new List<SpotPrice>();
        var end = GermanCalendar.StartOfDay(period.End.AddDays(1));
        for (var hour = GermanCalendar.StartOfDay(period.Start); hour < end; hour += Hour)
        {
            var local = TimeZoneInfo.ConvertTime(hour, GermanCalendar.TimeZone);
            var price = options.BaseEurPerMwh + Shape(local) + (Noise(options.Seed, hour) * options.VariationEurPerMwh);
            prices.Add(new SpotPrice(local, decimal.Round(price, 2, MidpointRounding.AwayFromZero)));
        }

        return prices;
    }

    // EUR/MWh added to the base by German local hour; a rough picture of a day-ahead curve with a lot of solar.
    private static decimal Shape(DateTimeOffset local)
    {
        var shape = local.Hour switch
        {
            < 6 => -20m,
            < 9 => 15m,
            < 16 => -10m,
            < 21 => 30m,
            _ => 0m,
        };
        return local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? shape - 10m : shape;
    }

    // A number in [-1, 1] from the seed and the hour (SplitMix64). HashCode and Random are not stable across
    // processes or .NET versions, so they would give different prices on another machine.
    private static decimal Noise(long seed, DateTimeOffset hour)
    {
        var x = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL + (ulong)(hour.UtcTicks / TimeSpan.TicksPerHour));
        x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL);
        x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EBUL);
        x ^= x >> 31;
        return ((decimal)(x >> 11) / (1UL << 53) * 2m) - 1m;
    }
}

/// <summary>The <see cref="ISpotPriceSource"/> backed by <see cref="SpotPriceGenerator"/>.</summary>
internal sealed class SyntheticSpotPriceSource(SpotPriceGenerator generator) : ISpotPriceSource
{
    public Task<IReadOnlyList<SpotPrice>> GetHourlyPricesAsync(BillingPeriod period, CancellationToken cancellationToken) =>
        Task.FromResult(generator.Generate(period));
}
