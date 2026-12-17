using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EnergyBillingEngine.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>
/// Customer and contract reads over HTTP. The clock stands at 22:30 UTC on 31 March 2031, which is already
/// 1 April in Germany: contracts and tariff changes starting on 1 April must count as in effect.
/// </summary>
public abstract class CustomersApiTests(DatabaseFixture database) : ApiTestBase(database)
{
    private static readonly DateTimeOffset Now = new(2031, 3, 31, 22, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_list_shows_market_locations_and_counts_only_contracts_active_on_the_german_day()
    {
        var seeded = await SeedAsync();
        using var client = ClockedClient();

        var customers = await client.GetFromJsonAsync<JsonElement>("api/billing/customers");

        var row = customers.EnumerateArray().Single(c => c.GetProperty("customerNumber").GetString() == seeded.CustomerNumber);
        row.GetProperty("id").GetGuid().ShouldBe(seeded.CustomerId);
        row.GetProperty("name").GetString().ShouldBe("Jürgen Groß");
        row.GetProperty("marketLocationIds").EnumerateArray().Select(m => m.GetString()).ShouldBe(["41373559241", "51238696781"]);
        // Ended 2030 contract: no; signed 2031-01-01: yes; starts 2031-04-01 (German today): yes.
        row.GetProperty("activeContracts").GetInt32().ShouldBe(2);
        row.GetProperty("contracts").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task A_customer_without_contracts_is_listed_with_zero_counts()
    {
        await using (var db = NewContext())
        {
            db.Customers.Add(new Customer(UniqueKey("K-"), "Erika Mustermann"));
            await db.SaveChangesAsync();
        }

        using var client = ClockedClient();
        var customers = await client.GetFromJsonAsync<JsonElement>("api/billing/customers");

        customers.EnumerateArray().ShouldContain(c =>
            c.GetProperty("name").GetString() == "Erika Mustermann"
            && c.GetProperty("contracts").GetInt32() == 0
            && c.GetProperty("marketLocationIds").GetArrayLength() == 0);
    }

    [Fact]
    public async Task One_customer_reads_back_by_key()
    {
        var seeded = await SeedAsync();
        using var client = ClockedClient();

        var customer = await client.GetFromJsonAsync<JsonElement>($"api/billing/customers/{seeded.CustomerId}");

        customer.GetProperty("customerNumber").GetString().ShouldBe(seeded.CustomerNumber);
        customer.GetProperty("name").GetString().ShouldBe("Jürgen Groß");
    }

    [Fact]
    public async Task Contracts_come_in_start_order_with_dates_status_and_todays_tariff()
    {
        var seeded = await SeedAsync();
        using var client = ClockedClient();

        var contracts = (await client.GetFromJsonAsync<JsonElement>($"api/billing/customers/{seeded.CustomerId}/contracts"))
            .EnumerateArray().ToList();

        contracts.Select(c => c.GetProperty("startDate").GetString()).ShouldBe(["2030-01-01", "2031-01-01", "2031-04-01"]);

        var ended = contracts[0];
        ended.GetProperty("endDate").GetString().ShouldBe("2030-12-31");
        ended.GetProperty("active").GetBoolean().ShouldBeFalse();
        ended.GetProperty("tariff").GetString().ShouldBe("Basic");

        var running = contracts[1];
        running.GetProperty("endDate").ValueKind.ShouldBe(JsonValueKind.Null);
        running.GetProperty("active").GetBoolean().ShouldBeTrue();
        running.GetProperty("marketLocationId").GetString().ShouldBe("51238696781");
        // The price change on 1 April is already in effect on the German day.
        running.GetProperty("tariff").GetString().ShouldBe("Basic April");
        running.GetProperty("tariffType").GetString().ShouldBe("Fixed");
        running.GetProperty("vatPercent").GetDecimal().ShouldBe(19m);

        var dynamic = contracts[2];
        dynamic.GetProperty("active").GetBoolean().ShouldBeTrue();
        dynamic.GetProperty("tariffType").GetString().ShouldBe("Dynamic");
        dynamic.GetProperty("vatPercent").GetDecimal().ShouldBe(7m);
    }

    [Fact]
    public async Task An_unknown_customer_is_404_for_both_reads()
    {
        using var client = ClockedClient();
        var unknown = Guid.NewGuid();

        using var customer = await client.GetAsync($"api/billing/customers/{unknown}");
        using var contracts = await client.GetAsync($"api/billing/customers/{unknown}/contracts");

        customer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        contracts.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await contracts.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString().ShouldBe("Unknown customer");
    }

    private HttpClient ClockedClient() => CreateClient(services => services.AddSingleton<TimeProvider>(new FixedTime(Now)));

    // Three contracts: one ended in 2030, one from 2031 with a price change on 1 April, a dynamic one from 1 April on a second MaLo.
    private async Task<(Guid CustomerId, string CustomerNumber)> SeedAsync()
    {
        await using var db = NewContext();
        var basic = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
        var basicApril = new Tariff("Basic April", Money.Eur(132m), Money.Eur(0.33m));
        var dynamic = Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m));
        var customer = new Customer(UniqueKey("K-"), "Jürgen Groß");

        var ended = customer.SignContract(UniqueKey("V-"), "51238696781", basic, new DateOnly(2030, 1, 1));
        ended.Terminate(new DateOnly(2030, 12, 31));
        var running = customer.SignContract(UniqueKey("V-"), "51238696781", basic, new DateOnly(2031, 1, 1));
        running.ChangeTariff(new DateOnly(2031, 4, 1), basicApril);
        customer.SignContract(UniqueKey("V-"), "41373559241", dynamic, new DateOnly(2031, 4, 1), VatRate.Reduced);

        db.AddRange(basic, basicApril, dynamic, customer);
        await db.SaveChangesAsync();
        return (customer.Id, customer.CustomerNumber);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerCustomersApiTests(SqlServerDatabase database) : CustomersApiTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleCustomersApiTests(OracleDatabase database) : CustomersApiTests(database);
