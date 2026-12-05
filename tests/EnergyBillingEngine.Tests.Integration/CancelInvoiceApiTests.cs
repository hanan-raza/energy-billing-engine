using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using UglyToad.PdfPig;

namespace EnergyBillingEngine.Tests.Integration;

/// <summary>Cancellation (Storno) over HTTP: the credit note, the cancelled invoice and the freed period, read back from the database.</summary>
public abstract class CancelInvoiceApiTests(DatabaseFixture database) : ApiTestBase(database)
{
    [Fact]
    public async Task Cancelling_creates_a_credit_note_with_negated_lines_and_totals()
    {
        var contractNumber = await SignContractAsync(2039, withNetworkFee: true);
        var invoice = await CreateInvoiceAsync(contractNumber, "2039-01-01", "2039-01-31");
        var invoiceId = invoice.GetProperty("id").GetGuid();
        var invoiceNumber = invoice.GetProperty("invoiceNumber").GetString();

        using var response = await Client.PostAsync($"api/billing/invoices/{invoiceId}/cancel", content: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var creditNote = await response.Content.ReadFromJsonAsync<JsonElement>();
        var creditNoteId = creditNote.GetProperty("id").GetGuid();
        response.Headers.Location!.AbsolutePath.ShouldEndWith($"/api/billing/invoices/{creditNoteId}", Case.Insensitive);
        creditNote.GetProperty("type").GetString().ShouldBe("CreditNote");
        creditNote.GetProperty("status").GetString().ShouldBe("Issued");
        creditNote.GetProperty("cancelledInvoiceNumber").GetString().ShouldBe(invoiceNumber);
        creditNote.GetProperty("invoiceNumber").GetString().ShouldNotBe(invoiceNumber);

        // 31 days × 0.328767 = 10.19, 250 kWh × 0.30 = 75.00, 250 kWh × 0.09 = 22.50; net 107.69, VAT 20.46, gross 128.15.
        invoice.GetProperty("grossTotal").GetDecimal().ShouldBe(128.15m);
        creditNote.GetProperty("netTotal").GetDecimal().ShouldBe(-107.69m);
        creditNote.GetProperty("vatTotal").GetDecimal().ShouldBe(-20.46m);
        creditNote.GetProperty("grossTotal").GetDecimal().ShouldBe(-128.15m);

        // Read back with a fresh context: what the database holds, not what the request had in memory.
        await using var db = NewContext();
        var original = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId);
        var saved = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == creditNoteId);
        original.Status.ShouldBe(InvoiceStatus.Cancelled);
        saved.Type.ShouldBe(InvoiceType.CreditNote);
        saved.Status.ShouldBe(InvoiceStatus.Issued);
        saved.IssuedOn.ShouldNotBeNull();
        saved.CancelledInvoiceId.ShouldBe(invoiceId);
        saved.Period.ShouldBe(original.Period);
        saved.Lines.Count.ShouldBe(4);
        foreach (var (line, reversed) in original.Lines.Zip(saved.Lines))
        {
            reversed.Position.ShouldBe(line.Position);
            reversed.Type.ShouldBe(line.Type);
            reversed.Quantity.ShouldBe(-line.Quantity);
            reversed.UnitPrice.ShouldBe(line.UnitPrice);
            reversed.Amount.ShouldBe(-line.Amount);
        }

        (original.GrossTotal + saved.GrossTotal).ShouldBe(Money.Eur(0m));
    }

    [Fact]
    public async Task The_credit_note_reads_back_and_prints_as_a_credit_note()
    {
        var contractNumber = await SignContractAsync(2040, withNetworkFee: false);
        var invoice = await CreateInvoiceAsync(contractNumber, "2040-01-01", "2040-01-31");
        var invoiceNumber = invoice.GetProperty("invoiceNumber").GetString();
        var creditNoteId = await CancelAsync(invoice.GetProperty("id").GetGuid());

        var creditNote = await Client.GetFromJsonAsync<JsonElement>($"api/billing/invoices/{creditNoteId}");
        var original = await Client.GetFromJsonAsync<JsonElement>($"api/billing/invoices/{invoice.GetProperty("id").GetGuid()}");
        var pdf = await Client.GetByteArrayAsync($"api/billing/invoices/{creditNoteId}/pdf");

        creditNote.GetProperty("cancelledInvoiceNumber").GetString().ShouldBe(invoiceNumber);
        original.GetProperty("status").GetString().ShouldBe("Cancelled");
        original.GetProperty("cancelledInvoiceNumber").ValueKind.ShouldBe(JsonValueKind.Null);

        // 31 × 0.328767 = 10.19 + 250 × 0.30 = 75.00 → net 85.19, gross 101.38 (2040 is a leap year; the divisor stays 365).
        using var document = PdfDocument.Open(pdf);
        var text = string.Join(" ", document.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
        text.ShouldContain("CREDIT NOTE");
        text.ShouldContain($"Cancels invoice {invoiceNumber}");
        text.ShouldContain("Amount credited -101.38 EUR");
    }

    [Fact]
    public async Task Cancelling_twice_returns_409_and_creates_no_second_credit_note()
    {
        var contractNumber = await SignContractAsync(2041, withNetworkFee: false);
        var invoiceId = (await CreateInvoiceAsync(contractNumber, "2041-01-01", "2041-01-31")).GetProperty("id").GetGuid();
        var creditNoteId = await CancelAsync(invoiceId);

        using var again = await Client.PostAsync($"api/billing/invoices/{invoiceId}/cancel", content: null);
        using var ofCreditNote = await Client.PostAsync($"api/billing/invoices/{creditNoteId}/cancel", content: null);

        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        again.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!.ShouldContain("already cancelled");
        ofCreditNote.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await using var db = NewContext();
        (await db.Invoices.CountAsync(i => i.CancelledInvoiceId == invoiceId)).ShouldBe(1);
        (await db.Invoices.CountAsync(i => i.CancelledInvoiceId == creditNoteId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_cancelled_period_can_be_billed_again()
    {
        var contractNumber = await SignContractAsync(2042, withNetworkFee: false);
        var first = await CreateInvoiceAsync(contractNumber, "2042-01-01", "2042-01-31");
        var request = new { contractNumber, from = "2042-01-01", to = "2042-01-31", startReadingKwh = 0m, endReadingKwh = 250m };

        using var beforeCancel = await Client.PostAsJsonAsync("api/billing/invoices", request);
        await CancelAsync(first.GetProperty("id").GetGuid());
        using var afterCancel = await Client.PostAsJsonAsync("api/billing/invoices", request);

        beforeCancel.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        afterCancel.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Cancelling_an_unknown_invoice_returns_404()
    {
        using var response = await Client.PostAsync($"api/billing/invoices/{Guid.NewGuid()}/cancel", content: null);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    private async Task<Guid> CancelAsync(Guid invoiceId)
    {
        using var response = await Client.PostAsync($"api/billing/invoices/{invoiceId}/cancel", content: null);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerCancelInvoiceApiTests(SqlServerDatabase database) : CancelInvoiceApiTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleCancelInvoiceApiTests(OracleDatabase database) : CancelInvoiceApiTests(database);
