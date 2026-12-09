using System.Globalization;
using System.Text;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Billing;

public sealed class CalculationTreeTests
{
    private readonly InMemoryBillingStore _store = new();
    private readonly FakeMeterData _meterData = new();
    private readonly BillingService _service;

    public CalculationTreeTests()
    {
        _service = new BillingService(_store, _meterData, new FakeSpotPrices(), FixedTime.April2, NullLogger<BillingService>.Instance);
    }

    [Fact]
    public async Task One_tariff_one_levy_and_vat_explain_the_whole_invoice()
    {
        Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        _store.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1)));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(1_000m, 1_310m)));

        Outline(invoice.Explain()).ShouldBe("""
            Invoice R-0000000001, gross total = 156.00 EUR [Net total + VAT]
              Net total = 131.09 EUR [Sum of the net line amounts]
                Base price Basic, 2030-03-01 to 2030-03-31 = 10.19 EUR [Days 2030-03-01 to 2030-03-31 × Base price per day, Basic, rounded half away from zero to cents]
                  Days 2030-03-01 to 2030-03-31 = 31 days
                  Base price per day, Basic = 0.328767 EUR/day [Base price per year, Basic ÷ Days per year, rounded half away from zero to 6 decimals]
                    Base price per year, Basic = 120 EUR/year
                    Days per year = 365 days
                Energy Basic, 2030-03-01 to 2030-03-31 = 93.00 EUR [Consumption 2030-03-01 to 2030-03-31 × Energy price, Basic, rounded half away from zero to cents]
                  Consumption 2030-03-01 to 2030-03-31 = 310 kWh [End reading − Start reading]
                    Start reading 2030-03-01 00:00 = 1000 kWh
                    End reading 2030-03-31 24:00 = 1310 kWh
                  Energy price, Basic = 0.30 EUR/kWh
                Network fee, 2030-03-01 to 2030-03-31 = 27.90 EUR [Consumption 2030-03-01 to 2030-03-31 × Network fee rate, rounded half away from zero to cents]
                  Consumption 2030-03-01 to 2030-03-31 = 310 kWh [End reading − Start reading]
                    Start reading 2030-03-01 00:00 = 1000 kWh
                    End reading 2030-03-31 24:00 = 1310 kWh
                  Network fee rate = 0.09 EUR/kWh
              VAT 19 % = 24.91 EUR [Net total × VAT rate 19 %, rounded half away from zero to cents]
                Net total = 131.09 EUR [Sum of the net line amounts]
                  Line 1: Base price Basic, 2030-03-01 to 2030-03-31 = 10.19 EUR
                  Line 2: Energy Basic, 2030-03-01 to 2030-03-31 = 93.00 EUR
                  Line 3: Network fee, 2030-03-01 to 2030-03-31 = 27.90 EUR
                VAT rate 19 % = 0.19 factor [VAT rate in percent ÷ 100]
                  VAT rate in percent = 19 %

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Every_leaf_is_a_plain_input_and_every_computed_node_says_how()
    {
        Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        _store.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1)));

        var tree = (await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 310m)))).Explain();

        var nodes = tree.DescendantsAndSelf().ToList();
        nodes.Where(n => n.Inputs.Count == 0).ShouldAllBe(n => n.Formula == null && !string.IsNullOrWhiteSpace(n.Label) && !string.IsNullOrWhiteSpace(n.Unit));
        nodes.Where(n => n.Inputs.Count > 0).ShouldAllBe(n => !string.IsNullOrWhiteSpace(n.Formula));
    }

    [Fact]
    public async Task Each_line_tree_ends_in_the_billed_amount_and_the_root_in_the_gross_total()
    {
        var contract = Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        contract.ChangeTariff(new DateOnly(2030, 3, 16), new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m)));
        _store.Levies.AddRange(
            new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1), new DateOnly(2030, 3, 20)),
            new Levy(LevyType.NetworkFee, Money.Eur(0.10m), new DateOnly(2030, 3, 21)),
            new Levy(LevyType.ElectricityTax, Money.Eur(0.0205m), new DateOnly(2030, 1, 1)));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 1_000m)));

        invoice.Lines.ShouldAllBe(l => l.Calculation != null && l.Calculation.Result == l.Amount.Amount && l.Calculation.Label == l.Description);
        invoice.Explain().Result.ShouldBe(invoice.GrossTotal.Amount);
    }

    [Fact]
    public async Task A_share_by_days_shows_both_running_totals()
    {
        var contract = Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        contract.ChangeTariff(new DateOnly(2030, 3, 16), new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m)));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 1_000m)));

        // 1000 kWh − 1000 kWh × 15/31 = 1000 − 483.87097 = 516.12903
        var quantity = invoice.Lines.Single(l => l.Description == "Energy Basic 2, 2030-03-16 to 2030-03-31").Calculation!.Inputs[0];
        Outline(quantity).ShouldBe("""
            Consumption 2030-03-16 to 2030-03-31 = 516.12903 kWh [Consumption 2030-03-01 to 2030-03-31 − Consumption 2030-03-01 to 2030-03-15]
              Consumption 2030-03-01 to 2030-03-31 = 1000 kWh [End reading − Start reading]
                Start reading 2030-03-01 00:00 = 0 kWh
                End reading 2030-03-31 24:00 = 1000 kWh
              Consumption 2030-03-01 to 2030-03-15 = 483.87097 kWh [Consumption 2030-03-01 to 2030-03-31 × Days 2030-03-01 to 2030-03-15 ÷ Days 2030-03-01 to 2030-03-31, rounded half away from zero to 5 decimals]
                Consumption 2030-03-01 to 2030-03-31 = 1000 kWh [End reading − Start reading]
                  Start reading 2030-03-01 00:00 = 0 kWh
                  End reading 2030-03-31 24:00 = 1000 kWh
                Days 2030-03-01 to 2030-03-15 = 15 days
                Days 2030-03-01 to 2030-03-31 = 31 days

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Interval_quantities_name_their_quarter_hours_and_band()
    {
        var tariff = new Tariff("Night saver", Money.Eur(120m), Money.Eur(0.30m));
        tariff.AddTimeOfUseBand("NT", new TimeOnly(22, 0), new TimeOnly(6, 0), Money.Eur(0.22m));
        Sign(tariff);
        var day = new DateOnly(2030, 3, 31);
        _meterData.Values.AddRange(FakeMeterData.Day(day, 0.25m));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(day, day), IntervalData.Instance));

        invoice.Lines.Where(l => l.Type == InvoiceLineType.Energy).Select(l => (l.Calculation!.Inputs[0].Formula, l.Calculation.Inputs[1].Label)).ShouldBe(
        [
            ("Sum of 64 quarter-hour values from meter-data-service outside the time-of-use bands", "Energy price, Night saver"),
            ("Sum of 28 quarter-hour values from meter-data-service from 22:00 to 06:00", "Energy price NT, Night saver"),
        ]);
    }

    [Fact]
    public void A_trace_that_does_not_end_in_the_line_value_is_refused()
    {
        var invoice = new Invoice("R-1", Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m))), BillingPeriod.Month(2030, 3));

        Should.Throw<ArgumentException>(() => invoice.AddLine(
            InvoiceLineType.Energy, "Energy", 100m, "kWh", Money.Eur(0.30m), quantityTrace: CalculationNode.Input("Consumption", 99m, "kWh")));
        Should.Throw<ArgumentException>(() => invoice.AddLine(
            InvoiceLineType.Energy, "Energy", 100m, "kWh", Money.Eur(0.30m), unitPriceTrace: CalculationNode.Input("Energy price", 0.31m, "EUR/kWh")));
    }

    [Fact]
    public void An_invoice_without_vat_cannot_be_explained_yet()
    {
        var invoice = new Invoice("R-1", Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m))), BillingPeriod.Month(2030, 3));
        invoice.AddLine(InvoiceLineType.Energy, "Energy", 100m, "kWh", Money.Eur(0.30m));

        Should.Throw<InvalidOperationException>(invoice.Explain);
    }

    [Fact]
    public void Lines_added_without_a_trace_still_explain_their_amount()
    {
        var invoice = new Invoice("R-1", Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m))), BillingPeriod.Month(2030, 3));

        var line = invoice.AddLine(InvoiceLineType.Energy, "Energy", 312.457m, "kWh", Money.Eur(0.324517m));

        Outline(line.Calculation!).ShouldBe("""
            Energy = 101.40 EUR [Quantity × Unit price, rounded half away from zero to cents]
              Quantity = 312.457 kWh
              Unit price = 0.324517 EUR/kWh

            """.ReplaceLineEndings("\n"));
    }

    private static string Outline(CalculationNode node)
    {
        var text = new StringBuilder();
        Append(node, 0);
        return text.ToString();

        void Append(CalculationNode current, int depth)
        {
            text.Append(' ', depth * 2)
                .Append(CultureInfo.InvariantCulture, $"{current.Label} = {current.Result} {current.Unit}")
                .Append(current.Formula is null ? string.Empty : $" [{current.Formula}]")
                .Append('\n');
            foreach (var input in current.Inputs)
            {
                Append(input, depth + 1);
            }
        }
    }

    private Contract Sign(Tariff tariff)
    {
        var contract = new Customer("K-1001", "Erika Mustermann").SignContract("V-2001", "51238696781", tariff, new DateOnly(2030, 1, 1));
        _store.Contracts.Add(contract);
        return contract;
    }
}
