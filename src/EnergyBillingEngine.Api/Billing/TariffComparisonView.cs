using EnergyBillingEngine.Application.Billing;

namespace EnergyBillingEngine.Api.Billing;

/// <summary>Fixed versus dynamic tariff (Tarifvergleich) for a customer over a period, as gross amounts.</summary>
/// <param name="PeriodStart">First requested day.</param>
/// <param name="PeriodEnd">Last requested day, inclusive.</param>
/// <param name="DynamicTariff">Name of the dynamic tariff compared against.</param>
/// <param name="Currency">ISO 4217 currency of all amounts.</param>
/// <param name="FixedTotal">What the period costs on the agreed fixed tariffs, VAT included.</param>
/// <param name="DynamicTotal">What it would cost on the dynamic tariff, VAT included.</param>
/// <param name="Saving">Fixed minus dynamic total; positive means the dynamic tariff is cheaper.</param>
/// <param name="SavingPercent">The saving in percent of the fixed total, 2 decimals; <c>null</c> if the fixed total is zero.</param>
/// <param name="Contracts">The same comparison per contract that supplies in the period.</param>
public sealed record TariffComparisonView(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    string DynamicTariff,
    string Currency,
    decimal FixedTotal,
    decimal DynamicTotal,
    decimal Saving,
    decimal? SavingPercent,
    IReadOnlyList<ContractComparisonView> Contracts)
{
    /// <summary>The view of a comparison.</summary>
    public static TariffComparisonView From(TariffComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        return new TariffComparisonView(
            comparison.Period.Start, comparison.Period.End, comparison.DynamicTariff, comparison.Currency,
            comparison.FixedTotal.Amount, comparison.DynamicTotal.Amount, comparison.Saving.Amount, comparison.SavingPercent,
            [.. comparison.Contracts.Select(c => new ContractComparisonView(
                c.ContractNumber, c.Period.Start, c.Period.End, c.FixedTariffs, c.ConsumptionKwh,
                c.FixedTotal.Amount, c.DynamicTotal.Amount, c.Saving.Amount, c.SavingPercent))]);
    }
}

/// <summary>Fixed versus dynamic tariff for one contract.</summary>
/// <param name="ContractNumber">The contract (Vertragsnummer).</param>
/// <param name="PeriodStart">First compared day: the later of the requested start and the start of supply.</param>
/// <param name="PeriodEnd">Last compared day, inclusive.</param>
/// <param name="FixedTariffs">The fixed tariffs in effect, in date order.</param>
/// <param name="ConsumptionKwh">The consumption both totals are calculated from.</param>
/// <param name="FixedTotal">Gross total on the fixed tariffs.</param>
/// <param name="DynamicTotal">Gross total on the dynamic tariff.</param>
/// <param name="Saving">Fixed minus dynamic total.</param>
/// <param name="SavingPercent">The saving in percent of the fixed total; <c>null</c> if the fixed total is zero.</param>
public sealed record ContractComparisonView(
    string ContractNumber,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    IReadOnlyList<string> FixedTariffs,
    decimal ConsumptionKwh,
    decimal FixedTotal,
    decimal DynamicTotal,
    decimal Saving,
    decimal? SavingPercent);
