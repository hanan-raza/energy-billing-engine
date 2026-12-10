using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EnergyBillingEngine.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>
/// The real API in memory (<see cref="WebApplicationFactory{TEntryPoint}"/>) against the class's database container.
/// Levy rates are shared by all tests of a database, so each test that adds rates bills its own year.
/// </summary>
public abstract class ApiTestBase : IntegrationTestBase, IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    protected ApiTestBase(DatabaseFixture database)
        : base(database)
    {
        // "Testing" loads no appsettings.Development.json, so only these settings point at a database.
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("BillingEngine:Database", Provider.ToString())
            .UseSetting("ConnectionStrings:Billing", ConnectionString)
            .UseSetting("MeterDataService:BaseUrl", "http://meter-data.invalid/"));
        Client = _factory.CreateClient();
    }

    protected HttpClient Client { get; }

    /// <summary>A client of the same API with some services replaced, e.g. fixed 15-minute values instead of meter-data-service.</summary>
    /// <remarks>The caller disposes the client; the factory it comes from is disposed with this test.</remarks>
    protected HttpClient CreateClient(Action<IServiceCollection> replaceServices) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(replaceServices)).CreateClient();

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Client.Dispose();
            _factory.Dispose();
        }
    }

    /// <summary>Saves a customer with a contract on the Basic tariff (120 EUR/year, 0.30 EUR/kWh) from 1 January of <paramref name="year"/>.</summary>
    protected async Task<string> SignContractAsync(int year, bool withNetworkFee, string customerName = "Erika Mustermann")
    {
        await using var db = NewContext();
        var tariff = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
        var customer = new Customer(UniqueKey("K-"), customerName);
        var contract = customer.SignContract(UniqueKey("V-"), "51238696781", tariff, new DateOnly(year, 1, 1));
        db.AddRange(tariff, customer);
        if (withNetworkFee)
        {
            db.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(year, 1, 1), new DateOnly(year, 12, 31)));
        }

        await db.SaveChangesAsync();
        return contract.ContractNumber;
    }

    /// <summary>Bills the contract over HTTP with readings 0 → 250 kWh and returns the invoice as JSON.</summary>
    protected async Task<JsonElement> CreateInvoiceAsync(string contractNumber, string from, string to)
    {
        using var response = await Client.PostAsJsonAsync("api/billing/invoices", new { contractNumber, from, to, startReadingKwh = 0m, endReadingKwh = 250m });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
