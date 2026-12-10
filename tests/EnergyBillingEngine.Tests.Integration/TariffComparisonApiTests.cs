using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>
/// The tariff comparison over HTTP: customer, contracts and tariffs from the database, 15-minute values and spot prices
/// fixed by the test. Year 2047 is this class's own, because levy rates are global.
/// </summary>
public abstract class TariffComparisonApiTests(DatabaseFixture database) : ApiTestBase(database)
{
    private static readonly DateOnly Day = new(2047, 6, 3);

    [Fact]
    public async Task The_comparison_returns_both_totals_the_saving_and_the_percentage()
    {
        var (customerId, contractNumber, dynamicId, _) = await SeedAsync();
        using var client = ComparisonClient();

        using var response = await client.GetAsync(Url(customerId, "2047-06-03", "2047-06-03", dynamicId));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        // 24 kWh, spot 80 EUR/MWh before noon and 120 after: fixed gross 11.53, dynamic gross 9.25 (see the unit tests).
        body.GetProperty("periodStart").GetString().ShouldBe("2047-06-03");
        body.GetProperty("periodEnd").GetString().ShouldBe("2047-06-03");
        body.GetProperty("dynamicTariff").GetString().ShouldBe("Dynamic");
        body.GetProperty("currency").GetString().ShouldBe("EUR");
        body.GetProperty("fixedTotal").GetDecimal().ShouldBe(11.53m);
        body.GetProperty("dynamicTotal").GetDecimal().ShouldBe(9.25m);
        body.GetProperty("saving").GetDecimal().ShouldBe(2.28m);
        body.GetProperty("savingPercent").GetDecimal().ShouldBe(19.77m);
        var contract = body.GetProperty("contracts").EnumerateArray().ShouldHaveSingleItem();
        contract.GetProperty("contractNumber").GetString().ShouldBe(contractNumber);
        contract.GetProperty("fixedTariffs").EnumerateArray().Select(t => t.GetString()).ShouldBe(["Basic"]);
        contract.GetProperty("consumptionKwh").GetDecimal().ShouldBe(24m);
        contract.GetProperty("saving").GetDecimal().ShouldBe(2.28m);
    }

    [Fact]
    public async Task An_unknown_customer_is_404()
    {
        var (_, _, dynamicId, _) = await SeedAsync();
        using var client = ComparisonClient();

        using var response = await client.GetAsync(Url(Guid.NewGuid(), "2047-06-03", "2047-06-03", dynamicId));

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_missing_tariff_or_a_reversed_period_is_400()
    {
        var (customerId, _, dynamicId, _) = await SeedAsync();
        using var client = ComparisonClient();

        using var missing = await client.GetAsync($"api/billing/customers/{customerId}/tariff-comparison?periodStart=2047-06-03&periodEnd=2047-06-03");
        using var reversed = await client.GetAsync(Url(customerId, "2047-06-04", "2047-06-03", dynamicId));

        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        reversed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Comparing_against_a_fixed_tariff_is_422()
    {
        var (customerId, _, _, fixedId) = await SeedAsync();
        using var client = ComparisonClient();

        using var response = await client.GetAsync(Url(customerId, "2047-06-03", "2047-06-03", fixedId));

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString().ShouldBe("Tariff Basic is not dynamic.");
    }

    private static string Url(Guid customerId, string from, string to, Guid tariffId) =>
        $"api/billing/customers/{customerId}/tariff-comparison?periodStart={from}&periodEnd={to}&dynamicTariffId={tariffId}";

    private HttpClient ComparisonClient() => CreateClient(services => services
        .AddSingleton<IMeterDataSource>(new OneDay(Day))
        .AddSingleton<ISpotPriceSource>(new OneDay(Day)));

    // A customer on Basic (120 EUR/year, 0.30 EUR/kWh) from 1 January 2047, a dynamic tariff with a 0.12 markup, and the network fee.
    private async Task<(Guid CustomerId, string ContractNumber, Guid DynamicId, Guid FixedId)> SeedAsync()
    {
        await using var db = NewContext();
        var basic = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
        var dynamic = Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m));
        var customer = new Customer(UniqueKey("K-"), "Erika Mustermann");
        var contract = customer.SignContract(UniqueKey("V-"), "51238696781", basic, new DateOnly(2047, 1, 1));
        db.AddRange(basic, dynamic, customer);
        // The four tests share the year; the first one adds the rate.
        if (!await db.Levies.AnyAsync(l => l.ValidFrom == new DateOnly(2047, 1, 1)))
        {
            db.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2047, 1, 1), new DateOnly(2047, 12, 31)));
        }

        await db.SaveChangesAsync();
        return (customer.Id, contract.ContractNumber, dynamic.Id, basic.Id);
    }

    // 0.25 kWh every quarter hour of one German day; 80 EUR/MWh for the hours before noon, 120 after.
    private sealed class OneDay(DateOnly day) : IMeterDataSource, ISpotPriceSource
    {
        public Task<IReadOnlyList<QuarterHourValue>> GetQuarterHoursAsync(string marketLocationId, BillingPeriod period, CancellationToken cancellationToken)
        {
            var values = new List<QuarterHourValue>();
            for (var start = GermanCalendar.StartOfDay(day); start < GermanCalendar.StartOfDay(day.AddDays(1)); start = start.AddMinutes(15))
            {
                values.Add(new QuarterHourValue(start, 0.25m));
            }

            return Task.FromResult<IReadOnlyList<QuarterHourValue>>(values);
        }

        public Task<IReadOnlyList<SpotPrice>> GetHourlyPricesAsync(BillingPeriod period, CancellationToken cancellationToken)
        {
            var start = GermanCalendar.StartOfDay(day);
            return Task.FromResult<IReadOnlyList<SpotPrice>>([.. Enumerable.Range(0, 24).Select(h => new SpotPrice(start.AddHours(h), h < 12 ? 80m : 120m))]);
        }
    }
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerTariffComparisonApiTests(SqlServerDatabase database) : TariffComparisonApiTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleTariffComparisonApiTests(OracleDatabase database) : TariffComparisonApiTests(database);
