using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Billing;

/// <summary>The billing service with a dynamic tariff: spot price per hour plus a markup, from 15-minute values.</summary>
public sealed class DynamicTariffBillingTests
{
    private static readonly DateOnly Monday = new(2030, 6, 3);

    private readonly InMemoryBillingStore _store = new();
    private readonly FakeMeterData _meterData = new();
    private readonly FakeSpotPrices _spotPrices = new();
    private readonly BillingService _service;

    public DynamicTariffBillingTests()
    {
        _service = new BillingService(_store, _meterData, _spotPrices, FixedTime.April2, NullLogger<BillingService>.Instance);
    }

    [Fact]
    public async Task A_dynamic_tariff_bills_the_average_spot_price_and_the_markup_separately()
    {
        Sign(Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));
        _store.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1)));
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, h => h < 12 ? 80m : 120m));

        var invoice = await BillMondayAsync();

        // 24 kWh: 12 × 0.08 + 12 × 0.12 = 2.40 EUR spot cost, 0.10 EUR/kWh on average; markup 24 × 0.12 = 2.88.
        // The network fee bills the 24 kWh once, although two lines show them.
        invoice.Lines.Select(l => (l.Type, l.Description, l.Quantity, l.UnitPrice.Amount, l.Amount.Amount)).ShouldBe(
        [
            (InvoiceLineType.BasePrice, "Base price Dynamic, 2030-06-03 to 2030-06-03", 1m, 0.328767m, 0.33m),
            (InvoiceLineType.Energy, "Energy at spot price Dynamic, 2030-06-03 to 2030-06-03", 24m, 0.1m, 2.40m),
            (InvoiceLineType.Energy, "Markup Dynamic, 2030-06-03 to 2030-06-03", 24m, 0.12m, 2.88m),
            (InvoiceLineType.Levy, "Network fee, 2030-06-03 to 2030-06-03", 24m, 0.09m, 2.16m),
            (InvoiceLineType.Vat, "VAT 19 %", 7.77m, 0.19m, 1.48m),
        ]);
        invoice.GrossTotal.ShouldBe(Money.Eur(9.25m));
    }

    [Fact]
    public async Task The_invoice_total_changes_when_the_spot_prices_change()
    {
        Sign(Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, _ => 100m));
        var cheap = await BillMondayAsync();

        // Same customer, same consumption, prices 50 EUR/MWh higher: 24 kWh × 0.05 = 1.20 EUR more net.
        _store.Invoices.Clear();
        _spotPrices.Prices.Clear();
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, _ => 150m));
        var expensive = await BillMondayAsync();

        (expensive.NetTotal - cheap.NetTotal).ShouldBe(Money.Eur(1.20m));
        SpotLine(cheap).Amount.ShouldBe(Money.Eur(2.40m));
        SpotLine(expensive).Amount.ShouldBe(Money.Eur(3.60m));
    }

    [Fact]
    public async Task A_fixed_tariff_does_not_depend_on_spot_prices()
    {
        Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));

        // No spot prices at all: a fixed tariff never asks for them.
        var invoice = await BillMondayAsync();

        invoice.Lines.Single(l => l.Type == InvoiceLineType.Energy).Amount.ShouldBe(Money.Eur(7.20m));
    }

    [Fact]
    public async Task A_change_from_fixed_to_dynamic_bills_each_part_its_own_way()
    {
        var contract = Sign(new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        contract.ChangeTariff(Monday.AddDays(1), Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));
        var tuesday = Monday.AddDays(1);
        _meterData.Values.AddRange([.. FakeMeterData.Day(Monday, 0.25m), .. FakeMeterData.Day(tuesday, 0.25m)]);
        _spotPrices.Prices.AddRange([.. DynamicTariffCalculatorTests.PricesOf(Monday, _ => 999m), .. DynamicTariffCalculatorTests.PricesOf(tuesday, _ => 100m)]);

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(Monday, tuesday), IntervalData.Instance));

        // Monday at the fixed 0.30; Tuesday's 24 kWh at 0.10 spot + 0.12 markup. Monday's spot prices are not used.
        invoice.Lines.Where(l => l.Type == InvoiceLineType.Energy).Select(l => (l.Description, l.Amount.Amount)).ShouldBe(
        [
            ("Energy Basic, 2030-06-03 to 2030-06-03", 7.20m),
            ("Energy at spot price Dynamic, 2030-06-04 to 2030-06-04", 2.40m),
            ("Markup Dynamic, 2030-06-04 to 2030-06-04", 2.88m),
        ]);
    }

    [Fact]
    public async Task The_spot_line_explains_its_average_price_down_to_the_days()
    {
        Sign(Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, h => h < 12 ? 80m : 120m));

        var line = SpotLine(await BillMondayAsync()).Calculation!;

        line.Result.ShouldBe(2.40m);
        var average = line.Inputs[1];
        average.Label.ShouldBe("Average spot price, 2030-06-03 to 2030-06-03");
        average.Result.ShouldBe(0.1m);
        average.Inputs[0].Result.ShouldBe(2.40m);
        average.Inputs[0].Inputs.ShouldHaveSingleItem().Label.ShouldBe("Spot cost 2030-06-03");
        average.Inputs[1].Result.ShouldBe(24m);
    }

    [Fact]
    public async Task A_dynamic_tariff_is_not_billed_from_a_reading_pair()
    {
        Sign(Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));

        var error = await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(Monday, Monday), new MeterReadings(0m, 24m))));

        error.Message.ShouldContain("is dynamic");
        _store.Invoices.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_missing_spot_price_is_refused_without_saving()
    {
        Sign(Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, _ => 100m).Where(p => p.HourStart.Hour != 20));

        await Should.ThrowAsync<BillingException>(BillMondayAsync);

        _store.Invoices.ShouldBeEmpty();
    }

    private Task<Invoice> BillMondayAsync() =>
        _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(Monday, Monday), IntervalData.Instance));

    private static InvoiceLine SpotLine(Invoice invoice) =>
        invoice.Lines.Single(l => l.Description.StartsWith("Energy at spot price", StringComparison.Ordinal));

    private Contract Sign(Tariff tariff)
    {
        var contract = new Customer("K-1001", "Erika Mustermann").SignContract("V-2001", "51238696781", tariff, new DateOnly(2030, 1, 1));
        _store.Contracts.Add(contract);
        return contract;
    }
}
