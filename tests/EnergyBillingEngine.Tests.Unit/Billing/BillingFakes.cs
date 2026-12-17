using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Tests.Unit.Billing;

/// <summary>An in-memory <see cref="IBillingStore"/>; saved invoices get a new key like a database row; other entities keep <c>Guid.Empty</c>, so lookups use references.</summary>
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
        Task.FromResult(Invoices.Any(i => i.Contract == contract && i.Type == InvoiceType.Invoice && i.Status != InvoiceStatus.Cancelled && i.Period.Intersect(period) is not null));

    public Task<Invoice?> FindInvoiceAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Invoices.SingleOrDefault(i => i.Id == id));

    /// <summary>Customers by key; add them with <see cref="AddCustomer"/>.</summary>
    public Dictionary<Guid, Customer> Customers { get; } = [];

    public List<Tariff> Tariffs { get; } = [];

    /// <summary>Adds the customer and its contracts under a new key, which the test uses for lookups.</summary>
    public Guid AddCustomer(Customer customer)
    {
        var id = Guid.NewGuid();
        Customers.Add(id, customer);
        Contracts.AddRange(customer.Contracts);
        return id;
    }

    /// <summary>Adds the tariff under a new key.</summary>
    public Guid AddTariff(Tariff tariff)
    {
        typeof(Tariff).GetProperty(nameof(Tariff.Id))!.SetValue(tariff, Guid.NewGuid());
        Tariffs.Add(tariff);
        return tariff.Id;
    }

    public Task<IReadOnlyList<Customer>> GetCustomersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Customer>>([.. Customers.Values.OrderBy(c => c.Name).ThenBy(c => c.CustomerNumber)]);

    public Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Customers.GetValueOrDefault(id));

    public Task<IReadOnlyList<Contract>> GetContractsAsync(Guid customerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Contract>>(Customers.TryGetValue(customerId, out var customer) ? customer.Contracts : []);

    public Task<Tariff?> FindTariffAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Tariffs.SingleOrDefault(t => t.Id == id));

    public Task<string> NextInvoiceNumberAsync(CancellationToken cancellationToken) =>
        Task.FromResult($"R-{++_lastNumber:D10}");

    public Task AddInvoiceAsync(Invoice invoice, CancellationToken cancellationToken)
    {
        AssignKey(invoice);
        Invoices.Add(invoice);
        return Task.CompletedTask;
    }

    public Task SaveCancellationAsync(Invoice creditNote, CancellationToken cancellationToken)
    {
        AssignKey(creditNote);
        Invoices.Add(creditNote);
        return Task.CompletedTask;
    }

    // EF Core generates the key when the entity is added; the setter is private, as in the domain.
    private static void AssignKey(Invoice invoice) =>
        typeof(Invoice).GetProperty(nameof(Invoice.Id))!.SetValue(invoice, Guid.NewGuid());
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

/// <summary>A clock that stands still, so invoice dates are known in advance.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    /// <summary>2 April 2030, 08:00 German summer time: the day after a March billing run.</summary>
    public static FixedTime April2 { get; } = new(new DateTimeOffset(2030, 4, 2, 8, 0, 0, TimeSpan.FromHours(2)));

    public DateTimeOffset Now { get; } = now;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
}

/// <summary>Spot prices set by the test; the default is empty, so a dynamic tariff without prices fails loudly.</summary>
internal sealed class FakeSpotPrices : ISpotPriceSource
{
    public List<SpotPrice> Prices { get; } = [];

    public Task<IReadOnlyList<SpotPrice>> GetHourlyPricesAsync(BillingPeriod period, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SpotPrice>>(Prices);
}
