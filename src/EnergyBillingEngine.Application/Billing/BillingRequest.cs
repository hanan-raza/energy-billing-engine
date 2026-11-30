using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>Request to bill one contract for a period.</summary>
/// <param name="ContractNumber">The contract (Vertragsnummer).</param>
/// <param name="Period">
/// The requested days. Only the days the contract supplies are billed, so a contract that started on the 10th
/// is billed from the 10th.
/// </param>
/// <param name="Consumption">Where the consumption comes from.</param>
public sealed record BillingRequest(string ContractNumber, BillingPeriod Period, ConsumptionBasis Consumption);

/// <summary>Source of the billed consumption.</summary>
public abstract record ConsumptionBasis;

/// <summary>
/// Meter-reading billing (Zählerstandsabrechnung): consumption = end reading − start reading. Typical for
/// household meters read once a year.
/// </summary>
/// <param name="StartReadingKwh">Reading at the start of the first billed day (00:00), kWh.</param>
/// <param name="EndReadingKwh">Reading at the end of the last billed day (24:00), kWh.</param>
/// <remarks>
/// One reading pair cannot tell when the energy was used, so the consumption is shared out by days across tariff
/// changes, and a tariff with time-of-use bands cannot be billed this way.
/// </remarks>
public sealed record MeterReadings(decimal StartReadingKwh, decimal EndReadingKwh) : ConsumptionBasis;

/// <summary>
/// Interval billing (Lastgangabrechnung): the 15-minute values of the market location from meter-data-service.
/// Each value is priced at the tariff and time-of-use band in effect at its start.
/// </summary>
public sealed record IntervalData : ConsumptionBasis
{
    /// <summary>The only instance; the request needs no further data.</summary>
    public static IntervalData Instance { get; } = new();

    private IntervalData()
    {
    }
}
