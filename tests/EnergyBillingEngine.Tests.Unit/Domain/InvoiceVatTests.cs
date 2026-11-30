using EnergyBillingEngine.Domain;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Domain;

public sealed class InvoiceVatTests
{
    private static Invoice NewInvoice()
    {
        var tariff = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
        var contract = new Customer("K-1001", "Erika Mustermann").SignContract("V-2001", "51238696781", tariff, new DateOnly(2026, 1, 1));
        return new Invoice("R-3001", contract, BillingPeriod.Month(2026, 3));
    }

    [Fact]
    public void The_vat_line_is_the_net_total_times_the_rate()
    {
        var invoice = NewInvoice();
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 400m, "kWh", Money.Eur(0.30m));
        invoice.AddLine(InvoiceLineType.BasePrice, "Base price", 31m, "days", Money.Eur(0.328767m));

        var vat = invoice.ApplyVat(VatRate.Standard);

        // Net 120.00 + 10.19 = 130.19; × 19 % = 24.7361 → 24.74
        (vat.Type, vat.Quantity, vat.Unit, vat.UnitPrice, vat.Amount)
            .ShouldBe((InvoiceLineType.Vat, 130.19m, "EUR", Money.Eur(0.19m), Money.Eur(24.74m)));
        vat.Description.ShouldBe("VAT 19 %");
        vat.Position.ShouldBe(3);
    }

    [Fact]
    public void Net_total_leaves_the_vat_out_and_gross_adds_it()
    {
        var invoice = NewInvoice();
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 400m, "kWh", Money.Eur(0.30m));
        invoice.ApplyVat(VatRate.Reduced);

        invoice.NetTotal.ShouldBe(Money.Eur(120.00m));
        invoice.VatTotal.ShouldBe(Money.Eur(8.40m));
        invoice.GrossTotal.ShouldBe(Money.Eur(128.40m));
        invoice.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void Before_vat_the_vat_total_is_zero_and_gross_equals_net()
    {
        var invoice = NewInvoice();
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 400m, "kWh", Money.Eur(0.30m));

        invoice.VatTotal.ShouldBe(Money.Eur(0m));
        invoice.GrossTotal.ShouldBe(invoice.NetTotal);
        invoice.IsComplete.ShouldBeFalse();
    }

    [Fact]
    public void A_vat_line_cannot_be_added_by_hand()
    {
        Should.Throw<ArgumentException>(() =>
            NewInvoice().AddLine(InvoiceLineType.Vat, "VAT", 100m, "EUR", Money.Eur(0.19m)));
    }

    [Fact]
    public void After_vat_no_line_and_no_second_vat_can_be_added()
    {
        // Otherwise the VAT would no longer match the net total it was computed on.
        var invoice = NewInvoice();
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 400m, "kWh", Money.Eur(0.30m));
        invoice.ApplyVat(VatRate.Standard);

        Should.Throw<InvalidOperationException>(() => invoice.AddLine(InvoiceLineType.Levy, "Electricity tax", 400m, "kWh", Money.Eur(0.0205m)));
        Should.Throw<InvalidOperationException>(() => invoice.ApplyVat(VatRate.Standard));
    }

    [Fact]
    public void A_credit_gets_negative_vat()
    {
        var invoice = NewInvoice();
        invoice.AddLine(InvoiceLineType.Energy, "Correction", -50m, "kWh", Money.Eur(0.07m));

        // -3.50 × 7 % = -0.245 → -0.25
        invoice.ApplyVat(VatRate.Reduced).Amount.ShouldBe(Money.Eur(-0.25m));
        invoice.GrossTotal.ShouldBe(Money.Eur(-3.75m));
    }
}
