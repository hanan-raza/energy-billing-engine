using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>
/// Fixed versus dynamic tariff (Tarifvergleich) for the contracts of one customer: what the period cost on the agreed
/// fixed tariffs, and what it would have cost on a dynamic tariff with the same consumption.
/// </summary>
/// <param name="Period">The requested days.</param>
/// <param name="DynamicTariff">Name of the dynamic tariff compared against.</param>
/// <param name="Contracts">One comparison per contract that supplies in the period.</param>
public sealed record TariffComparison(BillingPeriod Period, string DynamicTariff, IReadOnlyList<ContractComparison> Contracts)
{
    /// <summary>Currency of all totals.</summary>
    public string Currency => Contracts[0].FixedTotal.Currency;

    /// <summary>Gross total of all contracts on their fixed tariffs.</summary>
    public Money FixedTotal => Money.Sum(Contracts.Select(c => c.FixedTotal), Currency);

    /// <summary>Gross total of all contracts on the dynamic tariff.</summary>
    public Money DynamicTotal => Money.Sum(Contracts.Select(c => c.DynamicTotal), Currency);

    /// <summary>Fixed minus dynamic total: positive if the dynamic tariff is cheaper.</summary>
    public Money Saving => FixedTotal - DynamicTotal;

    /// <summary><see cref="Saving"/> in percent of <see cref="FixedTotal"/>; <c>null</c> if the fixed total is zero.</summary>
    public decimal? SavingPercent => ContractComparison.Percent(Saving, FixedTotal);
}

/// <summary>Fixed versus dynamic tariff for one contract.</summary>
/// <param name="ContractNumber">The contract (Vertragsnummer).</param>
/// <param name="Period">The days the contract supplies within the requested period.</param>
/// <param name="FixedTariffs">The fixed tariffs in effect, in date order.</param>
/// <param name="ConsumptionKwh">The consumption both totals are calculated from.</param>
/// <param name="FixedTotal">Gross total on the fixed tariffs: what the invoice says.</param>
/// <param name="DynamicTotal">Gross total had the dynamic tariff applied on every day.</param>
public sealed record ContractComparison(
    string ContractNumber, BillingPeriod Period, IReadOnlyList<string> FixedTariffs, decimal ConsumptionKwh, Money FixedTotal, Money DynamicTotal)
{
    /// <summary>Decimals of <see cref="SavingPercent"/>.</summary>
    public const int PercentDecimals = 2;

    /// <summary>Fixed minus dynamic total: positive if the dynamic tariff is cheaper.</summary>
    public Money Saving => FixedTotal - DynamicTotal;

    /// <summary><see cref="Saving"/> in percent of <see cref="FixedTotal"/>; <c>null</c> if the fixed total is zero.</summary>
    public decimal? SavingPercent => Percent(Saving, FixedTotal);

    // Relative to what the customer pays today, as a supplier would advertise it: "12.5 % cheaper than your current tariff".
    internal static decimal? Percent(Money saving, Money of) =>
        of.Amount == 0m ? null : decimal.Round(saving.Amount * 100m / of.Amount, PercentDecimals, MidpointRounding.AwayFromZero);
}
