using System.Text;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using UglyToad.PdfPig;

namespace EnergyBillingEngine.Tests.Unit.Billing;

/// <summary>Renders real invoices and reads the text back with PdfPig, so the tests check what is printed.</summary>
public sealed class InvoicePdfRendererTests
{
    private static readonly Customer Customer = new("K-1001", "Jürgen Weiß");
    private readonly InvoicePdfRenderer _renderer = new(new InvoicePdfOptions());

    [Fact]
    public async Task A_known_invoice_renders_as_a_pdf()
    {
        var pdf = _renderer.Render(await BillMarchAsync(), Customer);

        pdf.ShouldNotBeEmpty();
        Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
    }

    [Fact]
    public async Task Header_recipient_and_supply_are_printed()
    {
        var text = Text(_renderer.Render(await BillMarchAsync(), Customer));

        text.ShouldContain("Example Energy Supply GmbH");
        text.ShouldContain("INVOICE");
        text.ShouldContain("Invoice number R-0000000001");
        text.ShouldContain("Billing period 2030-03-01 to 2030-03-31");
        text.ShouldContain("Jürgen Weiß");
        text.ShouldContain("Customer number K-1001");
        text.ShouldContain("Contract V-2001");
        text.ShouldContain("Market location (MaLo) 51238696781");
    }

    [Fact]
    public async Task Every_net_line_is_printed_with_its_numbers()
    {
        var invoice = await BillMarchAsync();

        var text = Text(_renderer.Render(invoice, Customer));

        // 15 days × 0.328767 = 4.93; 150 kWh × 0.30 = 45.00; 310 kWh × 0.09 = 27.90 (network fee).
        text.ShouldContain("Base price Basic, 2030-03-01 to 2030-03-15");
        text.ShouldContain("15 days 0.328767 4.93");
        text.ShouldContain("150 kWh 0.30 45.00");
        text.ShouldContain("310 kWh 0.09 27.90");
        foreach (var line in invoice.Lines.Where(l => l.Type != InvoiceLineType.Vat))
        {
            text.ShouldContain(line.Amount.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task Totals_and_vat_breakdown_match_the_invoice()
    {
        var invoice = await BillMarchAsync();

        var text = Text(_renderer.Render(invoice, Customer));

        // Same numbers as the billing tests: 142.78 net, 27.13 VAT, 169.91 gross.
        invoice.GrossTotal.ShouldBe(Money.Eur(169.91m));
        text.ShouldContain("Net total 142.78 EUR");
        text.ShouldContain("VAT 19 % 27.13 EUR");
        text.ShouldContain("Amount due 169.91 EUR");
        text.ShouldContain("VAT breakdown");
        text.ShouldContain("19 % 142.78 27.13 169.91");
    }

    [Fact]
    public void A_long_invoice_continues_on_the_next_page_with_the_table_header()
    {
        var invoice = new Invoice("R-0000000002", Sign(), BillingPeriod.Year(2030));
        for (var day = 1; day <= 60; day++)
        {
            invoice.AddLine(InvoiceLineType.Energy, $"Energy day {day}", 10m, "kWh", Money.Eur(0.30m));
        }

        invoice.ApplyVat(VatRate.Standard);

        using var document = PdfDocument.Open(_renderer.Render(invoice, Customer));
        var pages = document.GetPages().Select(PageText).ToList();

        // Every page that carries lines repeats the column headers; the totals may start a page of their own.
        pages.Count.ShouldBeGreaterThan(1);
        pages.Where(p => p.Contains("Energy day", StringComparison.Ordinal)).Count().ShouldBeGreaterThan(1);
        pages.Where(p => p.Contains("Energy day", StringComparison.Ordinal)).ShouldAllBe(p => p.Contains("Pos Description Quantity Unit"));
        pages.ShouldAllBe(p => p.Contains("Invoice number R-0000000002"));
        pages[^1].ShouldContain($"Page {pages.Count} of {pages.Count}");
        pages[^1].ShouldContain("Amount due 214.20 EUR");
    }

    [Fact]
    public async Task The_configured_issuer_is_printed()
    {
        var renderer = new InvoicePdfRenderer(new InvoicePdfOptions { IssuerName = "Stadtwerke Beispiel", IssuerAddress = ["Am Markt 2", "54321 Beispielstadt"] });

        var text = Text(renderer.Render(await BillMarchAsync(), Customer));

        text.ShouldContain("Stadtwerke Beispiel");
        text.ShouldContain("54321 Beispielstadt");
        text.ShouldNotContain("Example Energy Supply");
    }

    [Fact]
    public async Task The_invoice_date_is_printed()
    {
        var text = Text(_renderer.Render(await BillMarchAsync(), Customer));

        text.ShouldContain("INVOICE");
        text.ShouldContain("Date 2030-04-02");
        text.ShouldContain("Amount due 169.91 EUR");
        text.ShouldNotContain("CANCELLED");
    }

    [Fact]
    public async Task A_credit_note_prints_as_such_with_negative_amounts()
    {
        var invoice = await BillMarchAsync();
        var creditNote = invoice.Cancel("R-0000000002", new DateOnly(2030, 4, 9));

        var text = Text(_renderer.Render(creditNote, Customer));

        text.ShouldContain("CREDIT NOTE");
        text.ShouldContain("Credit note number R-0000000002");
        text.ShouldContain("Date 2030-04-09");
        text.ShouldContain("Cancels invoice R-0000000001");
        text.ShouldContain("-15 days 0.328767 -4.93");
        text.ShouldContain("Net total -142.78 EUR");
        text.ShouldContain("Amount credited -169.91 EUR");
        text.ShouldNotContain("Amount due");
    }

    [Fact]
    public async Task A_cancelled_invoice_is_marked_when_printed_again()
    {
        var invoice = await BillMarchAsync();
        invoice.Cancel("R-0000000002", new DateOnly(2030, 4, 9));

        var text = Text(_renderer.Render(invoice, Customer));

        text.ShouldContain("CANCELLED");
        text.ShouldContain("Amount due 169.91 EUR");
    }

    [Fact]
    public void An_invoice_without_vat_is_not_printed()
    {
        var invoice = new Invoice("R-0000000003", Sign(), BillingPeriod.Month(2030, 3));
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 10m, "kWh", Money.Eur(0.30m));

        Should.Throw<InvalidOperationException>(() => _renderer.Render(invoice, Customer));
    }

    // A month with a price change on the 16th and two levies, billed by the real service.
    private static async Task<Invoice> BillMarchAsync()
    {
        var store = new InMemoryBillingStore();
        var contract = Sign();
        contract.ChangeTariff(new DateOnly(2030, 3, 16), new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m)));
        store.Contracts.Add(contract);
        store.Levies.AddRange(
            new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1)),
            new Levy(LevyType.ElectricityTax, Money.Eur(0.0205m), new DateOnly(2030, 1, 1)));
        return await new BillingService(store, new FakeMeterData(), new FakeSpotPrices(), FixedTime.April2, NullLogger<BillingService>.Instance)
            .BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(10_000m, 10_310m)));
    }

    private static Contract Sign() =>
        new Customer("K-1001", "Jürgen Weiß").SignContract("V-2001", "51238696781", new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)), new DateOnly(2030, 1, 1));

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join(" ", document.GetPages().Select(PageText));
    }

    // Words joined by single spaces, in reading order, so assertions can match printed phrases.
    private static string PageText(UglyToad.PdfPig.Content.Page page) => string.Join(" ", page.GetWords().Select(w => w.Text));
}
