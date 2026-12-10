using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Billing;

/// <summary>Fixed versus dynamic tariff from the same 15-minute values, priced like an invoice but never saved.</summary>
public sealed class TariffComparisonTests
{
    private static readonly DateOnly Monday = new(2030, 6, 3);
    private static readonly DateOnly Tuesday = Monday.AddDays(1);

    private readonly InMemoryBillingStore _store = new();
    private readonly FakeMeterData _meterData = new();
    private readonly FakeSpotPrices _spotPrices = new();
    private readonly BillingService _service;
    private readonly Guid _dynamicId;

    public TariffComparisonTests()
    {
        _service = new BillingService(_store, _meterData, _spotPrices, FixedTime.April2, NullLogger<BillingService>.Instance);
        _dynamicId = _store.AddTariff(Tariff.Dynamic("Dynamic", Money.Eur(120m), Money.Eur(0.12m)));
        _store.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1)));
    }

    [Fact]
    public async Task The_saving_is_the_fixed_minus_the_dynamic_gross_total()
    {
        var customer = Customer(Basic());
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, h => h < 12 ? 80m : 120m));

        var comparison = (await CompareAsync(customer, Monday, Monday))!;

        // 24 kWh on one day.
        // Fixed:   base 0.33 + energy 24 × 0.30 = 7.20 + network fee 24 × 0.09 = 2.16 → net 9.69, VAT 1.84, gross 11.53.
        // Dynamic: base 0.33 + spot 24 × 0.10 = 2.40 + markup 24 × 0.12 = 2.88 + 2.16 → net 7.77, VAT 1.48, gross 9.25.
        // Saving 11.53 − 9.25 = 2.28 EUR, 2.28 ÷ 11.53 = 19.7745… % → 19.77 %.
        comparison.FixedTotal.ShouldBe(Money.Eur(11.53m));
        comparison.DynamicTotal.ShouldBe(Money.Eur(9.25m));
        comparison.Saving.ShouldBe(Money.Eur(2.28m));
        comparison.SavingPercent.ShouldBe(19.77m);
        comparison.DynamicTariff.ShouldBe("Dynamic");
        comparison.Contracts.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            c => c.ContractNumber.ShouldBe("V-2001"),
            c => c.ConsumptionKwh.ShouldBe(24m),
            c => c.FixedTariffs.ShouldBe(["Basic"]),
            c => c.Saving.ShouldBe(Money.Eur(2.28m)));
    }

    [Fact]
    public async Task The_saving_is_negative_when_the_dynamic_tariff_costs_more()
    {
        var customer = Customer(Basic());
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, _ => 300m));

        var comparison = (await CompareAsync(customer, Monday, Monday))!;

        // Dynamic: 0.33 + spot 24 × 0.30 = 7.20 + markup 2.88 + 2.16 → net 12.57, VAT 2.39, gross 14.96.
        // Saving 11.53 − 14.96 = −3.43 EUR, −3.43 ÷ 11.53 = −29.748… % → −29.75 %.
        comparison.DynamicTotal.ShouldBe(Money.Eur(14.96m));
        comparison.Saving.ShouldBe(Money.Eur(-3.43m));
        comparison.SavingPercent.ShouldBe(-29.75m);
    }

    [Fact]
    public async Task The_fixed_total_is_what_the_invoice_says_and_comparing_saves_nothing()
    {
        var customer = Customer(Basic());
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, _ => 100m));

        var comparison = (await CompareAsync(customer, Monday, Monday))!;
        _store.Invoices.ShouldBeEmpty();

        // The first real invoice still gets the first number: the comparison drew none from the sequence.
        var invoice = await _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(Monday, Monday), IntervalData.Instance));
        invoice.InvoiceNumber.ShouldBe("R-0000000001");
        invoice.GrossTotal.ShouldBe(comparison.FixedTotal);
    }

    [Fact]
    public async Task A_price_change_splits_the_fixed_side_while_the_dynamic_tariff_runs_through()
    {
        var customer = Customer(Basic());
        _store.Contracts[0].ChangeTariff(Tuesday, new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m)));
        _meterData.Values.AddRange([.. FakeMeterData.Day(Monday, 0.25m), .. FakeMeterData.Day(Tuesday, 0.25m)]);
        _spotPrices.Prices.AddRange([.. DynamicTariffCalculatorTests.PricesOf(Monday, _ => 100m), .. DynamicTariffCalculatorTests.PricesOf(Tuesday, _ => 100m)]);

        var comparison = (await CompareAsync(customer, Monday, Tuesday))!;

        // Fixed:   Basic 0.33 + 7.20 on Monday, Basic 2 0.36 + 24 × 0.33 = 7.92 on Tuesday, network fee 48 × 0.09 = 4.32
        //          → net 20.13, VAT 3.82, gross 23.95.
        // Dynamic: base 2 × 0.328767 = 0.66 + spot 48 × 0.10 = 4.80 + markup 48 × 0.12 = 5.76 + 4.32 → net 15.54, VAT 2.95, gross 18.49.
        comparison.Contracts.ShouldHaveSingleItem().FixedTariffs.ShouldBe(["Basic", "Basic 2"]);
        comparison.FixedTotal.ShouldBe(Money.Eur(23.95m));
        comparison.DynamicTotal.ShouldBe(Money.Eur(18.49m));
        comparison.Saving.ShouldBe(Money.Eur(5.46m));
        comparison.SavingPercent.ShouldBe(22.80m);
    }

    [Fact]
    public async Task Each_contract_is_compared_and_the_totals_add_up()
    {
        var customer = Customer(Basic());
        _store.Customers[customer].SignContract("V-2002", "41373559241", Basic(), new DateOnly(2030, 1, 1));
        _meterData.Values.AddRange(FakeMeterData.Day(Monday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Monday, h => h < 12 ? 80m : 120m));

        var comparison = (await CompareAsync(customer, Monday, Monday))!;

        comparison.Contracts.Select(c => (c.ContractNumber, c.Saving.Amount)).ShouldBe([("V-2001", 2.28m), ("V-2002", 2.28m)]);
        comparison.FixedTotal.ShouldBe(Money.Eur(23.06m));
        comparison.DynamicTotal.ShouldBe(Money.Eur(18.50m));
        comparison.Saving.ShouldBe(Money.Eur(4.56m));
        comparison.SavingPercent.ShouldBe(19.77m);
    }

    [Fact]
    public async Task Only_the_supplied_days_are_compared()
    {
        var customer = Customer(Basic(), startDate: Tuesday);
        _meterData.Values.AddRange(FakeMeterData.Day(Tuesday, 0.25m));
        _spotPrices.Prices.AddRange(DynamicTariffCalculatorTests.PricesOf(Tuesday, h => h < 12 ? 80m : 120m));

        var comparison = (await CompareAsync(customer, Monday, Tuesday))!;

        comparison.Period.ShouldBe(new BillingPeriod(Monday, Tuesday));
        comparison.Contracts.ShouldHaveSingleItem().Period.ShouldBe(new BillingPeriod(Tuesday, Tuesday));
        comparison.Saving.ShouldBe(Money.Eur(2.28m));
    }

    [Fact]
    public async Task An_unknown_customer_gives_null()
    {
        (await _service.CompareTariffsAsync(Guid.NewGuid(), new BillingPeriod(Monday, Monday), _dynamicId)).ShouldBeNull();
    }

    [Fact]
    public async Task An_unknown_or_fixed_comparison_tariff_is_refused()
    {
        var customer = Customer(Basic());
        var fixedId = _store.AddTariff(Basic());
        var period = new BillingPeriod(Monday, Monday);

        (await Should.ThrowAsync<BillingException>(() => _service.CompareTariffsAsync(customer, period, Guid.NewGuid())))
            .Message.ShouldContain("does not exist");
        (await Should.ThrowAsync<BillingException>(() => _service.CompareTariffsAsync(customer, period, fixedId)))
            .Message.ShouldBe("Tariff Basic is not dynamic.");
    }

    [Fact]
    public async Task A_contract_on_a_dynamic_tariff_already_is_refused()
    {
        var customer = Customer(Tariff.Dynamic("Dynamic old", Money.Eur(100m), Money.Eur(0.10m)));

        var error = await Should.ThrowAsync<BillingException>(() => CompareAsync(customer, Monday, Monday));

        error.Message.ShouldContain("is on the dynamic tariff Dynamic old already");
    }

    [Fact]
    public async Task A_period_without_supply_is_refused()
    {
        var customer = Customer(Basic(), startDate: Tuesday);

        var error = await Should.ThrowAsync<BillingException>(() => CompareAsync(customer, Monday, Monday));

        error.Message.ShouldBe("No contract of the customer supplies between 2030-06-03 and 2030-06-03.");
    }

    [Fact]
    public void The_percentage_is_null_when_the_fixed_total_is_zero()
    {
        var comparison = new ContractComparison("V-1", new BillingPeriod(Monday, Monday), ["Free"], 0m, Money.Eur(0m), Money.Eur(1m));

        comparison.Saving.ShouldBe(Money.Eur(-1m));
        comparison.SavingPercent.ShouldBeNull();
    }

    private Task<TariffComparison?> CompareAsync(Guid customer, DateOnly from, DateOnly to) =>
        _service.CompareTariffsAsync(customer, new BillingPeriod(from, to), _dynamicId);

    private static Tariff Basic() => new("Basic", Money.Eur(120m), Money.Eur(0.30m));

    private Guid Customer(Tariff tariff, DateOnly? startDate = null)
    {
        var customer = new Customer("K-1001", "Erika Mustermann");
        customer.SignContract("V-2001", "51238696781", tariff, startDate ?? new DateOnly(2030, 1, 1));
        return _store.AddCustomer(customer);
    }
}
