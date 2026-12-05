using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Api.Billing;

/// <summary>An invoice with its totals and lines.</summary>
/// <param name="Id">Technical key, used in the URLs of this API.</param>
/// <param name="InvoiceNumber">Invoice number printed on the invoice (Rechnungsnummer).</param>
/// <param name="ContractNumber">The billed contract.</param>
/// <param name="Type">Invoice or credit note (Stornorechnung).</param>
/// <param name="Status">Draft, Issued or Cancelled.</param>
/// <param name="IssuedOn">Invoice date; <c>null</c> for a draft or an invoice issued before dates were recorded.</param>
/// <param name="CancelledInvoiceNumber">For a credit note, the number of the invoice it cancels.</param>
/// <param name="PeriodStart">First billed day.</param>
/// <param name="PeriodEnd">Last billed day, inclusive.</param>
/// <param name="Currency">ISO 4217 currency of all amounts.</param>
/// <param name="NetTotal">Sum of the net lines.</param>
/// <param name="VatTotal">VAT on the net total.</param>
/// <param name="GrossTotal">Amount to pay.</param>
/// <param name="Lines">Lines in printed order; the VAT line is last.</param>
public sealed record InvoiceView(
    Guid Id,
    string InvoiceNumber,
    string ContractNumber,
    InvoiceType Type,
    InvoiceStatus Status,
    DateOnly? IssuedOn,
    string? CancelledInvoiceNumber,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    string Currency,
    decimal NetTotal,
    decimal VatTotal,
    decimal GrossTotal,
    IReadOnlyList<InvoiceLineView> Lines)
{
    /// <summary>The view of a loaded invoice; its contract and, for a credit note, the cancelled invoice must be loaded.</summary>
    public static InvoiceView From(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        return new InvoiceView(
            invoice.Id, invoice.InvoiceNumber, invoice.Contract.ContractNumber,
            invoice.Type, invoice.Status, invoice.IssuedOn, invoice.CancelledInvoice?.InvoiceNumber,
            invoice.Period.Start, invoice.Period.End,
            invoice.Currency, invoice.NetTotal.Amount, invoice.VatTotal.Amount, invoice.GrossTotal.Amount,
            [.. invoice.Lines.Select(l => new InvoiceLineView(l.Position, l.Type, l.Description, l.Quantity, l.Unit, l.UnitPrice.Amount, l.Amount.Amount))]);
    }
}

/// <summary>One invoice line: quantity × unit price = amount, rounded to cents.</summary>
/// <param name="Position">Line number, starting at 1.</param>
/// <param name="Type">What the line charges for.</param>
/// <param name="Description">Printed text.</param>
/// <param name="Quantity">Billed quantity.</param>
/// <param name="Unit">Unit of the quantity.</param>
/// <param name="UnitPrice">Net price per unit.</param>
/// <param name="Amount">Line amount.</param>
public sealed record InvoiceLineView(
    int Position, InvoiceLineType Type, string Description, decimal Quantity, string Unit, decimal UnitPrice, decimal Amount);
