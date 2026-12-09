using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>Day-ahead spot prices of the German bidding zone (Day-Ahead-Börsenstrompreis), e.g. from a market data feed.</summary>
public interface ISpotPriceSource
{
    /// <summary>One price per hour of the German calendar days of <paramref name="period"/> (23, 24 or 25 per day).</summary>
    Task<IReadOnlyList<SpotPrice>> GetHourlyPricesAsync(BillingPeriod period, CancellationToken cancellationToken);
}

/// <summary>The day-ahead price of one hour.</summary>
/// <param name="HourStart">Start of the hour; any offset, compared as an instant.</param>
/// <param name="EurPerMwh">Price in EUR/MWh, as the exchange quotes it, at most 2 decimals; negative when supply exceeds demand.</param>
public sealed record SpotPrice(DateTimeOffset HourStart, decimal EurPerMwh)
{
    /// <summary>The same price in EUR/kWh, the unit of an invoice: EUR/MWh ÷ 1000, exact.</summary>
    public decimal EurPerKwh => EurPerMwh / 1000m;
}
