using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>15-minute consumption values of a market location (Lastgang), e.g. from meter-data-service.</summary>
public interface IMeterDataSource
{
    /// <summary>The stored quarter-hour values of the German calendar days of <paramref name="period"/>, in any order.</summary>
    /// <exception cref="BillingException">The market location is unknown to the source.</exception>
    Task<IReadOnlyList<QuarterHourValue>> GetQuarterHoursAsync(string marketLocationId, BillingPeriod period, CancellationToken cancellationToken);
}

/// <summary>Energy used in one quarter hour.</summary>
/// <param name="Start">Start of the quarter hour; any offset, compared as an instant.</param>
/// <param name="EnergyKwh">Energy in kWh, at most 5 decimal places.</param>
public sealed record QuarterHourValue(DateTimeOffset Start, decimal EnergyKwh);
