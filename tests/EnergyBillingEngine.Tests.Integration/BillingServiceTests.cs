using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>
/// The billing service with the real EF store, wired like the API does it. Levy rates are global, so each test
/// bills its own year: rates from another test would otherwise overlap and fail the calculation.
/// </summary>
public abstract class BillingServiceTests(DatabaseFixture database) : IntegrationTestBase(database)
{
    private readonly StubMeterData _meterData = new();

    [Fact]
    public async Task A_month_with_a_price_change_is_billed_and_saved_with_the_expected_total()
    {
        string contractNumber;
        await using (var setup = NewContext())
        {
            var basic = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
            var basic2 = new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m));
            var customer = new Customer(UniqueKey("K-"), "Erika Mustermann");
            var contract = customer.SignContract(UniqueKey("V-"), "51238696781", basic, new DateOnly(2030, 1, 1));
            contract.ChangeTariff(new DateOnly(2030, 3, 16), basic2);
            setup.AddRange(basic, basic2, customer);
            setup.Levies.AddRange(
                new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1), new DateOnly(2030, 12, 31)),
                new Levy(LevyType.ElectricityTax, Money.Eur(0.0205m), new DateOnly(2030, 1, 1), new DateOnly(2030, 12, 31)));
            await setup.SaveChangesAsync();
            contractNumber = contract.ContractNumber;
        }

        var invoice = await BillAsync(new BillingRequest(contractNumber, BillingPeriod.Month(2030, 3), new MeterReadings(10_000m, 10_310m)));

        // Same numbers as the unit test: 4.93 + 45.00 + 5.79 + 52.80 + 27.90 + 6.36 = 142.78 net, 27.13 VAT.
        invoice.GrossTotal.ShouldBe(Money.Eur(169.91m));

        await using var read = NewContext();
        var saved = await read.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoice.Id);
        saved.InvoiceNumber.ShouldMatch(@"^R-\d{10}$");
        saved.Lines.Count.ShouldBe(7);
        saved.NetTotal.ShouldBe(Money.Eur(142.78m));
        saved.VatTotal.ShouldBe(Money.Eur(27.13m));
        saved.GrossTotal.ShouldBe(Money.Eur(169.91m));
        saved.Lines.Select(l => l.Type).ShouldBe(
        [
            InvoiceLineType.BasePrice, InvoiceLineType.Energy, InvoiceLineType.BasePrice, InvoiceLineType.Energy,
            InvoiceLineType.Levy, InvoiceLineType.Levy, InvoiceLineType.Vat,
        ]);

        // The calculation trees come back from the JSON column exactly as they were built.
        saved.Explain().ShouldBe(invoice.Explain());
    }

    [Fact]
    public async Task Interval_data_uses_the_night_band_of_a_tariff_from_the_history()
    {
        // The banded tariff is a later change, so its bands must be loaded through the tariff history.
        string contractNumber;
        await using (var setup = NewContext())
        {
            var basic = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
            var night = new Tariff("Night saver", Money.Eur(120m), Money.Eur(0.30m));
            night.AddTimeOfUseBand("NT", new TimeOnly(22, 0), new TimeOnly(6, 0), Money.Eur(0.22m));
            var customer = new Customer(UniqueKey("K-"), "Max Mustermann");
            var contract = customer.SignContract(UniqueKey("V-"), "41373559241", basic, new DateOnly(2031, 1, 1));
            contract.ChangeTariff(new DateOnly(2031, 3, 1), night);
            setup.AddRange(basic, night, customer);
            await setup.SaveChangesAsync();
            contractNumber = contract.ContractNumber;
        }

        // 30 March 2031 is the 23-hour day: 92 quarter hours, 28 of them at night.
        var day = new DateOnly(2031, 3, 30);
        _meterData.Values.AddRange(StubMeterData.Day(day, 0.25m));

        var invoice = await BillAsync(new BillingRequest(contractNumber, new BillingPeriod(day, day), IntervalData.Instance));

        invoice.Lines.Where(l => l.Type == InvoiceLineType.Energy).Select(l => (l.Quantity, l.UnitPrice.Amount))
            .ShouldBe([(16m, 0.30m), (7m, 0.22m)]);
        invoice.GrossTotal.ShouldBe(Money.Eur(7.94m));
    }

    [Fact]
    public async Task Days_already_on_a_saved_invoice_are_not_billed_again()
    {
        string contractNumber;
        await using (var setup = NewContext())
        {
            var basic = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
            var customer = new Customer(UniqueKey("K-"), "Max Mustermann");
            contractNumber = customer.SignContract(UniqueKey("V-"), "41373559241", basic, new DateOnly(2032, 1, 1)).ContractNumber;
            setup.AddRange(basic, customer);
            await setup.SaveChangesAsync();
        }

        var first = await BillAsync(new BillingRequest(contractNumber, BillingPeriod.Month(2032, 1), new MeterReadings(0m, 100m)));
        var second = await BillAsync(new BillingRequest(contractNumber, BillingPeriod.Month(2032, 2), new MeterReadings(100m, 180m)));

        // The overlap check is a query on the saved invoices, so it must work on both databases.
        await Should.ThrowAsync<BillingException>(() => BillAsync(new BillingRequest(
            contractNumber, new BillingPeriod(new DateOnly(2032, 2, 15), new DateOnly(2032, 3, 15)), new MeterReadings(150m, 200m))));

        // Numbers come from a database sequence: unique and increasing.
        string.CompareOrdinal(second.InvoiceNumber, first.InvoiceNumber).ShouldBePositive();
    }

    // A new service scope per call, like one HTTP request in the API.
    private async Task<Invoice> BillAsync(BillingRequest request)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddInfrastructure(Provider, ConnectionString)
            .AddSingleton<IMeterDataSource>(_meterData)
            .AddScoped<BillingService>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BillingService>().BillAsync(request);
    }

    private sealed class StubMeterData : IMeterDataSource
    {
        public List<QuarterHourValue> Values { get; } = [];

        public Task<IReadOnlyList<QuarterHourValue>> GetQuarterHoursAsync(string marketLocationId, BillingPeriod period, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<QuarterHourValue>>(Values);

        public static IEnumerable<QuarterHourValue> Day(DateOnly day, decimal kwh)
        {
            for (var start = GermanCalendar.StartOfDay(day); start < GermanCalendar.StartOfDay(day.AddDays(1)); start = start.AddMinutes(15))
            {
                yield return new QuarterHourValue(start, kwh);
            }
        }
    }
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerBillingServiceTests(SqlServerDatabase database) : BillingServiceTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleBillingServiceTests(OracleDatabase database) : BillingServiceTests(database);
