using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>Persistence the billing service needs; implemented with EF Core in Infrastructure.</summary>
public interface IBillingStore
{
    /// <summary>The contract with its signed tariff, its tariff changes and all their time-of-use bands, or <c>null</c>.</summary>
    Task<Contract?> FindContractAsync(string contractNumber, CancellationToken cancellationToken);

    /// <summary>All levy rates valid on at least one day of <paramref name="period"/>.</summary>
    Task<IReadOnlyList<Levy>> GetLeviesAsync(BillingPeriod period, CancellationToken cancellationToken);

    /// <summary>True if a valid invoice of <paramref name="contract"/> already covers a day of <paramref name="period"/>; cancelled invoices and credit notes do not count.</summary>
    Task<bool> IsBilledAsync(Contract contract, BillingPeriod period, CancellationToken cancellationToken);

    /// <summary>The invoice with its lines, its contract and, for a credit note, the cancelled invoice (without lines), or <c>null</c>.</summary>
    Task<Invoice?> FindInvoiceAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>All customers with their contracts (without tariffs), ordered by name and customer number.</summary>
    Task<IReadOnlyList<Customer>> GetCustomersAsync(CancellationToken cancellationToken);

    /// <summary>The customer, or <c>null</c>.</summary>
    Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>All contracts of the customer, including ended ones, each loaded like <see cref="FindContractAsync"/>.</summary>
    Task<IReadOnlyList<Contract>> GetContractsAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The tariff with its time-of-use bands, or <c>null</c>.</summary>
    Task<Tariff?> FindTariffAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The next unused invoice number (Rechnungsnummer); numbers are never reused.</summary>
    Task<string> NextInvoiceNumberAsync(CancellationToken cancellationToken);

    /// <summary>Saves a new invoice with its lines.</summary>
    Task AddInvoiceAsync(Invoice invoice, CancellationToken cancellationToken);

    /// <summary>Saves a new credit note and the cancelled status of the invoice it cancels, in one transaction.</summary>
    /// <exception cref="InvoiceStatusException">The invoice was cancelled concurrently by another request.</exception>
    Task SaveCancellationAsync(Invoice creditNote, CancellationToken cancellationToken);
}
