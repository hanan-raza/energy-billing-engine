using System.Globalization;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;

namespace EnergyBillingEngine.Infrastructure.Persistence;

/// <summary>The billing store on SQL Server or Oracle.</summary>
internal sealed class EfBillingStore(BillingDbContext db) : IBillingStore
{
    /// <summary>Database sequence behind the invoice numbers; created by the migrations.</summary>
    public const string InvoiceNumberSequence = "InvoiceNumbers";

    public Task<Contract?> FindContractAsync(string contractNumber, CancellationToken cancellationToken) =>
        ContractsWithTariffs().SingleOrDefaultAsync(c => c.ContractNumber == contractNumber, cancellationToken);

    public async Task<IReadOnlyList<Contract>> GetContractsAsync(Guid customerId, CancellationToken cancellationToken) =>
        await ContractsWithTariffs()
            .Where(c => c.CustomerId == customerId)
            .OrderBy(c => c.StartDate).ThenBy(c => c.ContractNumber)
            .ToListAsync(cancellationToken);

    public Task<Tariff?> FindTariffAsync(Guid id, CancellationToken cancellationToken) =>
        db.Tariffs.Include(t => t.TimeOfUseBands).SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Levy>> GetLeviesAsync(BillingPeriod period, CancellationToken cancellationToken) =>
        await db.Levies
            .Where(l => l.ValidFrom <= period.End && (l.ValidTo == null || l.ValidTo >= period.Start))
            .ToListAsync(cancellationToken);

    public Task<bool> IsBilledAsync(Contract contract, BillingPeriod period, CancellationToken cancellationToken) =>
        db.Invoices.AnyAsync(
            // After a cancellation (Storno) the period is open again for the corrected invoice.
            i => i.ContractId == contract.Id
                && i.Type == InvoiceType.Invoice && i.Status != InvoiceStatus.Cancelled
                && i.Period.Start <= period.End && i.Period.End >= period.Start,
            cancellationToken);

    public Task<Invoice?> FindInvoiceAsync(Guid id, CancellationToken cancellationToken) =>
        db.Invoices
            .Include(i => i.Lines)
            .Include(i => i.Contract)
            .Include(i => i.CancelledInvoice)
            .AsSplitQuery()
            .SingleOrDefaultAsync(i => i.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Customer>> GetCustomersAsync(CancellationToken cancellationToken) =>
        await db.Customers
            .AsNoTracking()
            .Include(c => c.Contracts)
            .OrderBy(c => c.Name).ThenBy(c => c.CustomerNumber)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

    public Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken) =>
        db.Customers.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<string> NextInvoiceNumberAsync(CancellationToken cancellationToken)
    {
        // A sequence, not MAX(number) + 1: two billing runs at the same time can never get the same number.
        // Numbers lost to a failed run leave gaps, which is fine as long as numbers are unique and never reused.
        // The SQL differs per provider; ToListAsync runs it as written (SQL Server allows NEXT VALUE FOR only at the top level).
        var sql = db.Database.IsOracle()
            ? $"SELECT \"{InvoiceNumberSequence}\".NEXTVAL AS \"Value\" FROM DUAL"
            : $"SELECT NEXT VALUE FOR [{InvoiceNumberSequence}] AS [Value]";
        var next = (await db.Database.SqlQueryRaw<long>(sql).ToListAsync(cancellationToken)).Single();
        return string.Create(CultureInfo.InvariantCulture, $"R-{next:D10}");
    }

    public async Task AddInvoiceAsync(Invoice invoice, CancellationToken cancellationToken)
    {
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveCancellationAsync(Invoice creditNote, CancellationToken cancellationToken)
    {
        // The cancelled invoice is tracked from FindInvoiceAsync, so one SaveChanges writes its status and the credit note together.
        db.Invoices.Add(creditNote);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Two requests loaded the invoice as issued at the same time; the unique index on CancelledInvoiceId let only one through.
            if (!await db.Invoices.AnyAsync(i => i.CancelledInvoiceId == creditNote.CancelledInvoiceId, cancellationToken))
            {
                throw;
            }

            throw new InvoiceStatusException($"Invoice {creditNote.CancelledInvoice?.InvoiceNumber} is already cancelled.", ex);
        }
    }

    // Pricing needs every tariff of the history with its bands; split queries avoid one wide cartesian join.
    private IQueryable<Contract> ContractsWithTariffs() =>
        db.Contracts
            .Include(c => c.Tariff).ThenInclude(t => t.TimeOfUseBands)
            .Include(c => c.TariffChanges).ThenInclude(c => c.Tariff).ThenInclude(t => t.TimeOfUseBands)
            .AsSplitQuery();
}
