using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>Persistence the billing service needs; implemented with EF Core in Infrastructure.</summary>
public interface IBillingStore
{
    /// <summary>The contract with its signed tariff, its tariff changes and all their time-of-use bands, or <c>null</c>.</summary>
    Task<Contract?> FindContractAsync(string contractNumber, CancellationToken cancellationToken);

    /// <summary>All levy rates valid on at least one day of <paramref name="period"/>.</summary>
    Task<IReadOnlyList<Levy>> GetLeviesAsync(BillingPeriod period, CancellationToken cancellationToken);

    /// <summary>True if an invoice of <paramref name="contract"/> already covers a day of <paramref name="period"/>.</summary>
    Task<bool> IsBilledAsync(Contract contract, BillingPeriod period, CancellationToken cancellationToken);

    /// <summary>The invoice with its lines and contract, or <c>null</c>.</summary>
    Task<Invoice?> FindInvoiceAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The customer, or <c>null</c>.</summary>
    Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The next unused invoice number (Rechnungsnummer); numbers are never reused.</summary>
    Task<string> NextInvoiceNumberAsync(CancellationToken cancellationToken);

    /// <summary>Saves a new invoice with its lines.</summary>
    Task AddInvoiceAsync(Invoice invoice, CancellationToken cancellationToken);
}
