using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Tests.Unit.Billing;

/// <summary>An in-memory <see cref="IBillingStore"/>; entities keep <c>Guid.Empty</c> keys, so lookups use references.</summary>
internal sealed class InMemoryBillingStore : IBillingStore
{
    private int _lastNumber;

    public List<Contract> Contracts { get; } = [];

    public List<Levy> Levies { get; } = [];

    public List<Invoice> Invoices { get; } = [];

    public Task<Contract?> FindContractAsync(string contractNumber, CancellationToken cancellationToken) =>
        Task.FromResult(Contracts.SingleOrDefault(c => c.ContractNumber == contractNumber));

    public Task<IReadOnlyList<Levy>> GetLeviesAsync(BillingPeriod period, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Levy>>(
            [.. Levies.Where(l => l.ValidFrom <= period.End && (l.ValidTo is null || l.ValidTo >= period.Start))]);

    public Task<bool> IsBilledAsync(Contract contract, BillingPeriod period, CancellationToken cancellationToken) =>
        Task.FromResult(Invoices.Any(i => i.Contract == contract && i.Period.Intersect(period) is not null));

    public Task<Invoice?> FindInvoiceAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Invoices.SingleOrDefault(i => i.Id == id));

    public Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult<Customer?>(null);

    public Task<string> NextInvoiceNumberAsync(CancellationToken cancellationToken) =>
        Task.FromResult($"R-{++_lastNumber:D10}");

    public Task AddInvoiceAsync(Invoice invoice, CancellationToken cancellationToken)
    {
        Invoices.Add(invoice);
        return Task.CompletedTask;
    }
}

internal sealed class FakeMeterData : IMeterDataSource
{
    public List<QuarterHourValue> Values { get; } = [];

    public Task<IReadOnlyList<QuarterHourValue>> GetQuarterHoursAsync(string marketLocationId, BillingPeriod period, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<QuarterHourValue>>(Values);

    /// <summary>One value per quarter hour of the German day: 92, 96 or 100 values.</summary>
    public static IEnumerable<QuarterHourValue> Day(DateOnly day, decimal kwhPerQuarterHour)
    {
        for (var start = GermanCalendar.StartOfDay(day); start < GermanCalendar.StartOfDay(day.AddDays(1)); start = start.AddMinutes(15))
        {
            yield return new QuarterHourValue(start, kwhPerQuarterHour);
        }
    }
}
