using System.Globalization;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace EnergyBillingEngine.Infrastructure.Pdf;

/// <summary>Renders an invoice as an A4 PDF with QuestPDF: issuer, recipient, line table, totals and VAT breakdown.</summary>
/// <remarks>
/// The PDF only prints what the invoice already holds. Every amount comes from the stored lines, so the printed
/// invoice, the API and the calculation tree always show the same numbers.
/// </remarks>
internal sealed class InvoicePdfRenderer : IInvoicePdfRenderer
{
    private static readonly CultureInfo Numbers = CultureInfo.InvariantCulture;
    private readonly InvoicePdfOptions _options;

    public InvoicePdfRenderer(InvoicePdfOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;

        // Free for individuals and companies under the revenue limit of the QuestPDF community licence.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render(Invoice invoice, Customer customer) => Compose(invoice, customer).GeneratePdf();

    /// <summary>The document before it is written; also rendered to images to check the layout by eye.</summary>
    internal IDocument Compose(Invoice invoice, Customer customer)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(customer);
        if (!invoice.IsComplete)
        {
            throw new InvalidOperationException($"Invoice {invoice.InvoiceNumber} has no VAT line yet; only a complete invoice is printed.");
        }

        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(2, Unit.Centimetre);
            page.DefaultTextStyle(style => style.FontSize(9.5f));

            page.Header().Element(header => Header(header, invoice));
            page.Content().PaddingVertical(16).Element(content => Content(content, invoice, customer));
            page.Footer().Element(Footer);
        }))
        .WithMetadata(new DocumentMetadata
        {
            Title = $"Invoice {invoice.InvoiceNumber}",
            Author = _options.IssuerName,
            Subject = $"Contract {invoice.Contract.ContractNumber}, {Day(invoice.Period.Start)} to {Day(invoice.Period.End)}",
        });
    }

    private void Header(IContainer container, Invoice invoice) =>
        container.Row(row =>
        {
            row.RelativeItem().Column(issuer =>
            {
                issuer.Item().Text(_options.IssuerName).FontSize(13).SemiBold();
                foreach (var line in _options.IssuerAddress)
                {
                    issuer.Item().Text(line).FontColor(Colors.Grey.Darken2);
                }
            });

            row.RelativeItem().AlignRight().Column(facts =>
            {
                var creditNote = invoice.Type == InvoiceType.CreditNote;
                facts.Item().AlignRight().Text(creditNote ? "CREDIT NOTE" : "INVOICE").FontSize(18).SemiBold();
                facts.Item().AlignRight().Text($"{(creditNote ? "Credit note" : "Invoice")} number {invoice.InvoiceNumber}");
                if (invoice.IssuedOn is { } issuedOn)
                {
                    facts.Item().AlignRight().Text($"Date {Day(issuedOn)}");
                }

                if (invoice.CancelledInvoice is { } cancelled)
                {
                    facts.Item().AlignRight().Text($"Cancels invoice {cancelled.InvoiceNumber}").SemiBold();
                }

                if (invoice.Status == InvoiceStatus.Cancelled)
                {
                    // A re-printed copy must not look payable.
                    facts.Item().AlignRight().Text("CANCELLED").FontColor(Colors.Red.Darken2).SemiBold();
                }

                facts.Item().AlignRight().Text($"Billing period {Day(invoice.Period.Start)} to {Day(invoice.Period.End)}");
            });
        });

    private static void Content(IContainer container, Invoice invoice, Customer customer) =>
        container.Column(column =>
        {
            column.Spacing(14);

            column.Item().Row(row =>
            {
                row.RelativeItem().Column(recipient =>
                {
                    recipient.Item().Text("Bill to").FontColor(Colors.Grey.Darken1);
                    recipient.Item().Text(customer.Name).SemiBold();
                    recipient.Item().Text($"Customer number {customer.CustomerNumber}");
                });
                row.RelativeItem().Column(supply =>
                {
                    supply.Item().Text("Supply").FontColor(Colors.Grey.Darken1);
                    supply.Item().Text($"Contract {invoice.Contract.ContractNumber}");
                    supply.Item().Text($"Market location (MaLo) {invoice.Contract.MarketLocationId}");
                });
            });

            column.Item().Element(lines => LineTable(lines, invoice));
            column.Item().AlignRight().Width(250).Element(totals => Totals(totals, invoice));
            column.Item().Element(vat => VatBreakdown(vat, invoice));

            column.Item().PaddingTop(6).Text(
                "All prices are net; VAT is shown separately. Amounts are rounded to cents once per line. " +
                "Every amount on this invoice can be explained step by step, down to the prices, meter readings and days it was calculated from.")
                .FontSize(8).FontColor(Colors.Grey.Darken1);
        });

    private static void LineTable(IContainer container, Invoice invoice) =>
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.ConstantColumn(24);
                columns.RelativeColumn(5);
                columns.RelativeColumn(1.6f);
                columns.ConstantColumn(40);
                columns.RelativeColumn(1.6f);
                columns.RelativeColumn(1.5f);
            });

            table.Header(header =>
            {
                header.Cell().Element(HeaderCell).Text("Pos");
                header.Cell().Element(HeaderCell).Text("Description");
                header.Cell().Element(HeaderCell).AlignRight().Text("Quantity");
                header.Cell().Element(HeaderCell).PaddingLeft(6).Text("Unit");
                header.Cell().Element(HeaderCell).AlignRight().Text("Unit price");
                header.Cell().Element(HeaderCell).AlignRight().Text($"Amount {invoice.Currency}");
            });

            foreach (var line in invoice.Lines.Where(l => l.Type != InvoiceLineType.Vat))
            {
                table.Cell().Element(BodyCell).Text(line.Position.ToString(Numbers));
                table.Cell().Element(BodyCell).Text(line.Description);
                table.Cell().Element(BodyCell).AlignRight().Text(Quantity(line.Quantity));
                table.Cell().Element(BodyCell).PaddingLeft(6).Text(line.Unit);
                table.Cell().Element(BodyCell).AlignRight().Text(UnitPrice(line.UnitPrice.Amount));
                table.Cell().Element(BodyCell).AlignRight().Text(Amount(line.Amount.Amount));
            }
        });

    private static void Totals(IContainer container, Invoice invoice)
    {
        var vat = VatLine(invoice);
        container.Column(column =>
        {
            column.Item().Element(row => TotalRow(row, "Net total", invoice.NetTotal, bold: false));
            column.Item().Element(row => TotalRow(row, vat.Description, invoice.VatTotal, bold: false));
            column.Item().BorderTop(1).PaddingTop(3).Element(row => TotalRow(row, invoice.Type == InvoiceType.CreditNote ? "Amount credited" : "Amount due", invoice.GrossTotal, bold: true));
        });
    }

    private static void TotalRow(IContainer container, string label, Money amount, bool bold) =>
        container.PaddingVertical(2).Row(row =>
        {
            var text = row.RelativeItem().Text(label);
            var value = row.ConstantItem(110).AlignRight().Text($"{Amount(amount.Amount)} {amount.Currency}");
            if (bold)
            {
                text.SemiBold();
                value.SemiBold();
            }
        });

    private static void VatBreakdown(IContainer container, Invoice invoice)
    {
        // One rate per invoice today; the table is the place for more rates once mixed invoices exist.
        var vat = VatLine(invoice);
        container.Column(column =>
        {
            column.Item().Text("VAT breakdown").SemiBold();
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                });

                table.Header(header =>
                {
                    header.Cell().Element(HeaderCell).Text("VAT rate");
                    header.Cell().Element(HeaderCell).AlignRight().Text($"Net amount {invoice.Currency}");
                    header.Cell().Element(HeaderCell).AlignRight().Text($"VAT {invoice.Currency}");
                    header.Cell().Element(HeaderCell).AlignRight().Text($"Gross amount {invoice.Currency}");
                });

                table.Cell().Element(BodyCell).Text($"{(vat.UnitPrice.Amount * 100m).ToString("0.##", Numbers)} %");
                table.Cell().Element(BodyCell).AlignRight().Text(Amount(vat.Quantity));
                table.Cell().Element(BodyCell).AlignRight().Text(Amount(vat.Amount.Amount));
                table.Cell().Element(BodyCell).AlignRight().Text(Amount(vat.Quantity + vat.Amount.Amount));
            });
        });
    }

    private static void Footer(IContainer container) =>
        container.AlignCenter().Text(text =>
        {
            text.DefaultTextStyle(style => style.FontSize(8).FontColor(Colors.Grey.Darken1));
            text.Span("Page ");
            text.CurrentPageNumber();
            text.Span(" of ");
            text.TotalPages();
        });

    private static InvoiceLine VatLine(Invoice invoice) => invoice.Lines.Single(l => l.Type == InvoiceLineType.Vat);

    private static IContainer HeaderCell(IContainer container) =>
        container.DefaultTextStyle(style => style.SemiBold()).BorderBottom(1).BorderColor(Colors.Grey.Darken1).PaddingVertical(4).PaddingHorizontal(2);

    private static IContainer BodyCell(IContainer container) =>
        container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(4).PaddingHorizontal(2);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", Numbers);

    private static string Amount(decimal value) => value.ToString("#,##0.00", Numbers);

    // Quantities keep the places they have (up to 5 for kWh) but drop trailing zeros: 310, 516.12903.
    private static string Quantity(decimal value) => value.ToString("#,##0.#####", Numbers);

    // Unit prices show at least cents and up to the 6 stored places: 0.30, 0.328767.
    private static string UnitPrice(decimal value) => value.ToString("#,##0.00####", Numbers);
}
