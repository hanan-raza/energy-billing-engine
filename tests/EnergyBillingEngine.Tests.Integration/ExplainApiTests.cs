using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>Create an invoice over HTTP, then ask it to explain itself.</summary>
public abstract partial class ExplainApiTests(DatabaseFixture database) : ApiTestBase(database)
{
    [Fact]
    public async Task A_created_invoice_explains_its_gross_total()
    {
        var contractNumber = await SignContractAsync(2033, withNetworkFee: true);

        using var created = await Client.PostAsJsonAsync("api/billing/invoices", new
        {
            contractNumber,
            from = "2033-03-01",
            to = "2033-03-31",
            startReadingKwh = 1000m,
            endReadingKwh = 1310m,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var invoice = await created.Content.ReadFromJsonAsync<JsonElement>();
        invoice.GetProperty("grossTotal").GetDecimal().ShouldBe(156.00m);

        // The Location header leads to the saved invoice.
        using var saved = await Client.GetAsync(created.Headers.Location);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);

        var id = invoice.GetProperty("id").GetGuid();
        var invoiceNumber = invoice.GetProperty("invoiceNumber").GetString();
        var tree = await Client.GetFromJsonAsync<JsonElement>($"api/billing/invoices/{id}/explain");

        // 10.19 base price + 93.00 energy + 27.90 network fee = 131.09 net; 24.91 VAT.
        tree.GetProperty("label").GetString().ShouldBe($"Invoice {invoiceNumber}, gross total");
        tree.GetProperty("result").GetDecimal().ShouldBe(156.00m);
        tree.GetProperty("unit").GetString().ShouldBe("EUR");
        tree.GetProperty("formula").GetString().ShouldBe("Net total + VAT");
        Labels(tree.GetProperty("inputs")).ShouldBe(["Net total", "VAT 19 %"]);

        var net = tree.GetProperty("inputs")[0];
        Labels(net.GetProperty("inputs")).ShouldBe(
        [
            "Base price Basic, 2033-03-01 to 2033-03-31",
            "Energy Basic, 2033-03-01 to 2033-03-31",
            "Network fee, 2033-03-01 to 2033-03-31",
        ]);
        var energy = net.GetProperty("inputs")[1];
        Labels(energy.GetProperty("inputs")).ShouldBe(["Consumption 2033-03-01 to 2033-03-31", "Energy price, Basic"]);
        Labels(energy.GetProperty("inputs")[0].GetProperty("inputs")).ShouldBe(["Start reading 2033-03-01 00:00", "End reading 2033-03-31 24:00"]);
    }

    [Fact]
    public async Task The_explanation_reads_without_internal_keys()
    {
        var contractNumber = await SignContractAsync(2034, withNetworkFee: false);
        var id = await CreateAsync(contractNumber, "2034-01-01", "2034-01-31");

        var tree = await Client.GetFromJsonAsync<JsonElement>($"api/billing/invoices/{id}/explain");

        var nodes = Flatten(tree).ToList();
        nodes.ShouldAllBe(n => !GuidPattern().IsMatch(n.GetProperty("label").GetString()!));
        nodes.ShouldAllBe(n => !string.IsNullOrWhiteSpace(n.GetProperty("unit").GetString()));

        // Plain inputs have no formula property at all; computed values always have one.
        nodes.Where(n => n.GetProperty("inputs").GetArrayLength() == 0).ShouldAllBe(n => !HasFormula(n));
        nodes.Where(n => n.GetProperty("inputs").GetArrayLength() > 0).ShouldAllBe(n => HasFormula(n));
    }

    [Fact]
    public async Task An_unknown_invoice_is_404()
    {
        using var response = await Client.GetAsync($"api/billing/invoices/{Guid.NewGuid()}/explain");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_invoice_from_before_calculation_trees_is_409()
    {
        var contractNumber = await SignContractAsync(2035, withNetworkFee: false);
        var id = await CreateAsync(contractNumber, "2035-01-01", "2035-01-31");
        await using (var db = NewContext())
        {
            // What lines saved before Day 36 look like.
            await db.Set<InvoiceLine>()
                .Where(l => EF.Property<Guid>(l, "InvoiceId") == id)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.Calculation, (CalculationNode?)null));
        }

        using var response = await Client.GetAsync($"api/billing/invoices/{id}/explain");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Requests_that_cannot_be_billed_get_problem_details()
    {
        var contractNumber = await SignContractAsync(2036, withNetworkFee: false);

        using var oneReading = await Client.PostAsJsonAsync("api/billing/invoices", new { contractNumber, from = "2036-01-01", to = "2036-01-31", startReadingKwh = 1m });
        oneReading.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var reversed = await Client.PostAsJsonAsync("api/billing/invoices", new { contractNumber, from = "2036-02-01", to = "2036-01-01", startReadingKwh = 1m, endReadingKwh = 2m });
        reversed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var unknown = await Client.PostAsJsonAsync("api/billing/invoices", new { contractNumber = "V-UNKNOWN", from = "2036-01-01", to = "2036-01-31", startReadingKwh = 1m, endReadingKwh = 2m });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await unknown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString().ShouldBe("Contract V-UNKNOWN does not exist.");

        await CreateAsync(contractNumber, "2036-01-01", "2036-01-31");
        using var twice = await Client.PostAsJsonAsync("api/billing/invoices", new { contractNumber, from = "2036-01-15", to = "2036-02-15", startReadingKwh = 1m, endReadingKwh = 2m });
        twice.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    private async Task<Guid> CreateAsync(string contractNumber, string from, string to) =>
        (await CreateInvoiceAsync(contractNumber, from, to)).GetProperty("id").GetGuid();

    private static string[] Labels(JsonElement nodes) => [.. nodes.EnumerateArray().Select(n => n.GetProperty("label").GetString()!)];

    private static bool HasFormula(JsonElement node) => node.TryGetProperty("formula", out _);

    private static IEnumerable<JsonElement> Flatten(JsonElement node) =>
        node.GetProperty("inputs").EnumerateArray().SelectMany(Flatten).Prepend(node);

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerExplainApiTests(SqlServerDatabase database) : ExplainApiTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleExplainApiTests(OracleDatabase database) : ExplainApiTests(database);
