using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Api.Billing;

/// <summary>One row of the customer list.</summary>
/// <param name="Id">Technical key.</param>
/// <param name="CustomerNumber">Customer number (Kundennummer).</param>
/// <param name="Name">Name of the person or company.</param>
/// <param name="MarketLocationIds">The supplied market locations (MaLo-IDs) of all contracts, each once, sorted.</param>
/// <param name="ActiveContracts">Contracts that supply on the requested day.</param>
/// <param name="Contracts">All contracts, including ended and not yet started ones.</param>
public sealed record CustomerSummaryView(
    Guid Id, string CustomerNumber, string Name, IReadOnlyList<string> MarketLocationIds, int ActiveContracts, int Contracts)
{
    /// <summary>The row of a customer whose contracts are loaded, counting the contracts active on <paramref name="today"/>.</summary>
    public static CustomerSummaryView From(Customer customer, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return new CustomerSummaryView(
            customer.Id,
            customer.CustomerNumber,
            customer.Name,
            [.. customer.Contracts.Select(c => c.MarketLocationId).Distinct().Order(StringComparer.Ordinal)],
            customer.Contracts.Count(c => c.IsActiveOn(today)),
            customer.Contracts.Count);
    }
}

/// <summary>A customer without contracts.</summary>
/// <param name="Id">Technical key.</param>
/// <param name="CustomerNumber">Customer number (Kundennummer).</param>
/// <param name="Name">Name of the person or company.</param>
public sealed record CustomerView(Guid Id, string CustomerNumber, string Name)
{
    /// <summary>The view of a customer.</summary>
    public static CustomerView From(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return new CustomerView(customer.Id, customer.CustomerNumber, customer.Name);
    }
}

/// <summary>A supply contract (Liefervertrag) with the tariff in effect on the requested day.</summary>
/// <param name="Id">Technical key.</param>
/// <param name="ContractNumber">Contract number (Vertragsnummer).</param>
/// <param name="MarketLocationId">The supplied market location (MaLo-ID).</param>
/// <param name="StartDate">First day of supply (Lieferbeginn).</param>
/// <param name="EndDate">Last day of supply (Lieferende); <c>null</c> while open-ended.</param>
/// <param name="Active">True if the contract supplies on the requested day.</param>
/// <param name="Tariff">Name of the tariff in effect on the requested day.</param>
/// <param name="TariffType">Fixed or dynamic (Tarifart).</param>
/// <param name="VatPercent">VAT rate of the invoices, e.g. 19.</param>
public sealed record ContractView(
    Guid Id,
    string ContractNumber,
    string MarketLocationId,
    DateOnly StartDate,
    DateOnly? EndDate,
    bool Active,
    string Tariff,
    TariffType TariffType,
    decimal VatPercent)
{
    /// <summary>The view of a contract loaded with its tariff history, as of <paramref name="today"/>.</summary>
    public static ContractView From(Contract contract, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contract);
        var tariff = contract.TariffOn(today);
        return new ContractView(
            contract.Id,
            contract.ContractNumber,
            contract.MarketLocationId,
            contract.StartDate,
            contract.EndDate,
            contract.IsActiveOn(today),
            tariff.Name,
            tariff.Type,
            contract.VatRate.Percent);
    }
}
