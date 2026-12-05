using EnergyBillingEngine.Domain;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Domain;

/// <summary>Issuing and cancelling (Storno) invoices: Draft → Issued → Cancelled, plus a credit note that reverses every line.</summary>
public sealed class InvoiceCancellationTests
{
    private static readonly DateOnly April2 = new(2030, 4, 2);

    [Fact]
    public void A_new_invoice_is_a_draft_without_a_date()
    {
        var invoice = new Invoice("R-1", Sign(), BillingPeriod.Month(2030, 3));

        invoice.Type.ShouldBe(InvoiceType.Invoice);
        invoice.Status.ShouldBe(InvoiceStatus.Draft);
        invoice.IssuedOn.ShouldBeNull();
        invoice.CancelledInvoice.ShouldBeNull();
    }

    [Fact]
    public void Issuing_a_complete_invoice_records_the_invoice_date()
    {
        var invoice = Complete();

        invoice.Issue(April2);

        invoice.Status.ShouldBe(InvoiceStatus.Issued);
        invoice.IssuedOn.ShouldBe(April2);
    }

    [Fact]
    public void An_invoice_without_vat_cannot_be_issued()
    {
        var invoice = new Invoice("R-1", Sign(), BillingPeriod.Month(2030, 3));
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 10m, "kWh", Money.Eur(0.30m));

        Should.Throw<InvoiceStatusException>(() => invoice.Issue(April2)).Message.ShouldContain("no VAT line");
        invoice.Status.ShouldBe(InvoiceStatus.Draft);
    }

    [Fact]
    public void An_invoice_is_issued_only_once()
    {
        var invoice = Issued();

        Should.Throw<InvoiceStatusException>(() => invoice.Issue(April2.AddDays(1)));
        invoice.IssuedOn.ShouldBe(April2);
    }

    [Fact]
    public void Cancelling_returns_an_issued_credit_note_and_cancels_the_invoice()
    {
        var invoice = Issued();

        var creditNote = invoice.Cancel("R-2", April2.AddDays(5));

        invoice.Status.ShouldBe(InvoiceStatus.Cancelled);
        creditNote.Type.ShouldBe(InvoiceType.CreditNote);
        creditNote.Status.ShouldBe(InvoiceStatus.Issued);
        creditNote.InvoiceNumber.ShouldBe("R-2");
        creditNote.IssuedOn.ShouldBe(April2.AddDays(5));
        creditNote.CancelledInvoice.ShouldBeSameAs(invoice);
        creditNote.Contract.ShouldBeSameAs(invoice.Contract);
        creditNote.Period.ShouldBe(invoice.Period);
        creditNote.Currency.ShouldBe(invoice.Currency);
    }

    [Fact]
    public void The_credit_note_reverses_every_line_and_the_totals()
    {
        var invoice = Issued();

        var creditNote = invoice.Cancel("R-2", April2);

        creditNote.Lines.Count.ShouldBe(invoice.Lines.Count);
        foreach (var (original, reversed) in invoice.Lines.Zip(creditNote.Lines))
        {
            reversed.Position.ShouldBe(original.Position);
            reversed.Type.ShouldBe(original.Type);
            reversed.Description.ShouldBe(original.Description);
            reversed.Unit.ShouldBe(original.Unit);
            reversed.UnitPrice.ShouldBe(original.UnitPrice);
            reversed.Quantity.ShouldBe(-original.Quantity);
            reversed.Amount.ShouldBe(-original.Amount);
        }

        // 31 × 0.328767 = 10.19; 312.457 × 0.324517 = 101.40; 0.125 kWh × 1.00 = 0.13 (half away from zero, both signs).
        invoice.NetTotal.ShouldBe(Money.Eur(111.72m));
        creditNote.NetTotal.ShouldBe(Money.Eur(-111.72m));
        creditNote.VatTotal.ShouldBe(-invoice.VatTotal);
        creditNote.GrossTotal.ShouldBe(-invoice.GrossTotal);
        (invoice.GrossTotal + creditNote.GrossTotal).ShouldBe(Money.Eur(0m));
        creditNote.Lines[^1].Type.ShouldBe(InvoiceLineType.Vat);
    }

    [Fact]
    public void The_credit_note_can_be_explained_down_to_the_original_inputs()
    {
        var invoice = Issued();
        var creditNote = invoice.Cancel("R-2", April2);

        var tree = creditNote.Explain();

        tree.Result.ShouldBe(-invoice.GrossTotal.Amount);
        var basePrice = creditNote.Lines[0].Calculation!;
        basePrice.Result.ShouldBe(-10.19m);
        var quantity = basePrice.Inputs[0];
        quantity.Result.ShouldBe(-31m);
        quantity.Formula.ShouldBe("−1 × quantity of line 1 on invoice R-1");
        quantity.Inputs.ShouldHaveSingleItem().Result.ShouldBe(31m);
        basePrice.Inputs[1].ShouldBe(invoice.Lines[0].Calculation!.Inputs[1]);
    }

    [Fact]
    public void A_cancelled_invoice_cannot_be_cancelled_again()
    {
        var invoice = Issued();
        invoice.Cancel("R-2", April2);

        Should.Throw<InvoiceStatusException>(() => invoice.Cancel("R-3", April2)).Message.ShouldContain("already cancelled");
    }

    [Fact]
    public void A_draft_cannot_be_cancelled()
    {
        var invoice = Complete();

        Should.Throw<InvoiceStatusException>(() => invoice.Cancel("R-2", April2)).Message.ShouldContain("draft");
        invoice.Status.ShouldBe(InvoiceStatus.Draft);
    }

    [Fact]
    public void A_credit_note_cannot_be_cancelled()
    {
        var creditNote = Issued().Cancel("R-2", April2);

        Should.Throw<InvoiceStatusException>(() => creditNote.Cancel("R-3", April2)).Message.ShouldContain("credit note");
        creditNote.Status.ShouldBe(InvoiceStatus.Issued);
    }

    [Fact]
    public void A_credit_note_is_not_dated_before_its_invoice()
    {
        var invoice = Issued();

        Should.Throw<ArgumentException>(() => invoice.Cancel("R-2", April2.AddDays(-1)));
        invoice.Status.ShouldBe(InvoiceStatus.Issued);
    }

    [Fact]
    public void A_credit_note_takes_no_further_lines()
    {
        var creditNote = Issued().Cancel("R-2", April2);

        Should.Throw<InvalidOperationException>(() => creditNote.AddLine(InvoiceLineType.Energy, "Energy", 1m, "kWh", Money.Eur(0.30m)));
    }

    private static Contract Sign() =>
        new Customer("K-1001", "Erika Mustermann").SignContract("V-2001", "51238696781", new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)), new DateOnly(2030, 1, 1));

    private static Invoice Complete()
    {
        var invoice = new Invoice("R-1", Sign(), BillingPeriod.Month(2030, 3));
        invoice.AddLine(InvoiceLineType.BasePrice, "Base price March", 31m, "days", Money.Eur(0.328767m));
        invoice.AddLine(InvoiceLineType.Energy, "Energy March", 312.457m, "kWh", Money.Eur(0.324517m));
        invoice.AddLine(InvoiceLineType.Levy, "Rounding check", 0.125m, "kWh", Money.Eur(1m));
        invoice.ApplyVat(VatRate.Standard);
        return invoice;
    }

    private static Invoice Issued()
    {
        var invoice = Complete();
        invoice.Issue(April2);
        return invoice;
    }
}
