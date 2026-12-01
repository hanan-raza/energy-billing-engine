using System.Net;
using System.Text;
using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using UglyToad.PdfPig;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>Create an invoice over HTTP, then download it as PDF and read the printed text back.</summary>
public abstract class InvoicePdfApiTests(DatabaseFixture database) : ApiTestBase(database)
{
    [Fact]
    public async Task A_saved_invoice_downloads_as_a_pdf_with_its_totals()
    {
        var contractNumber = await SignContractAsync(2037, withNetworkFee: false, customerName: "Jürgen Weiß-Ørsted");
        var invoice = await CreateInvoiceAsync(contractNumber, "2037-01-01", "2037-01-31");
        var invoiceNumber = invoice.GetProperty("invoiceNumber").GetString();

        using var response = await Client.GetAsync($"api/billing/invoices/{invoice.GetProperty("id").GetGuid()}/pdf");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        response.Content.Headers.ContentDisposition!.FileName.ShouldBe($"{invoiceNumber}.pdf");
        var pdf = await response.Content.ReadAsByteArrayAsync();
        Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");

        // Read from the database, not from memory: 31 days × 0.328767 = 10.19, 250 kWh × 0.30 = 75.00,
        // net 85.19, VAT 16.19 (16.1861), gross 101.38.
        using var document = PdfDocument.Open(pdf);
        var text = string.Join(" ", document.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
        text.ShouldContain($"Invoice number {invoiceNumber}");
        text.ShouldContain("Jürgen Weiß-Ørsted");
        text.ShouldContain($"Contract {contractNumber}");
        text.ShouldContain("Net total 85.19 EUR");
        text.ShouldContain("Amount due 101.38 EUR");
    }

    [Fact]
    public async Task An_invoice_without_its_vat_line_is_not_printed()
    {
        var contractNumber = await SignContractAsync(2038, withNetworkFee: false);
        var id = (await CreateInvoiceAsync(contractNumber, "2038-01-01", "2038-01-31")).GetProperty("id").GetGuid();
        await using (var db = NewContext())
        {
            // What an invoice saved before VAT lines existed looks like.
            await db.Set<InvoiceLine>()
                .Where(l => EF.Property<Guid>(l, "InvoiceId") == id && l.Type == InvoiceLineType.Vat)
                .ExecuteDeleteAsync();
        }

        using var response = await Client.GetAsync($"api/billing/invoices/{id}/pdf");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_unknown_invoice_has_no_pdf()
    {
        using var response = await Client.GetAsync($"api/billing/invoices/{Guid.NewGuid()}/pdf");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerInvoicePdfApiTests(SqlServerDatabase database) : InvoicePdfApiTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleInvoicePdfApiTests(OracleDatabase database) : InvoicePdfApiTests(database);
