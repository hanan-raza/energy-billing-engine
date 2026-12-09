using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Billing;

public sealed class DynamicTariffCalculatorTests
{
    private static readonly DateOnly Monday = new(2030, 6, 3);

    [Fact]
    public void Each_quarter_hour_is_priced_at_the_spot_price_of_its_hour()
    {
        // Hours 0–11 at 80 EUR/MWh, 12–23 at 120; 0.25 kWh per quarter hour = 1 kWh per hour.
        var cost = DynamicTariffCalculator.Calculate(FakeMeterData.Day(Monday, 0.25m), PricesOf(Monday, h => h < 12 ? 80m : 120m));

        // 12 kWh × 0.08 + 12 kWh × 0.12 = 0.96 + 1.44 = 2.40 EUR for 24 kWh, 0.10 EUR/kWh on average.
        cost.TotalKwh.ShouldBe(24m);
        cost.SpotCost.ShouldBe(2.40m);
        cost.AverageSpotPricePerKwh.ShouldBe(0.1m);
        cost.Days.ShouldHaveSingleItem().ShouldBe(new DynamicEnergyDay(Monday, 96, 24m, 2.40m));
    }

    [Fact]
    public void The_total_changes_when_the_spot_prices_change()
    {
        var values = FakeMeterData.Day(Monday, 0.25m).ToList();
        var before = DynamicTariffCalculator.Calculate(values, PricesOf(Monday, _ => 100m));

        // One hour 500 EUR/MWh more expensive: its 1 kWh costs 0.50 EUR more; nothing else moves.
        var after = DynamicTariffCalculator.Calculate(values, PricesOf(Monday, h => h == 18 ? 600m : 100m));

        before.SpotCost.ShouldBe(2.40m);
        after.SpotCost.ShouldBe(2.90m);
        (after.SpotCost - before.SpotCost).ShouldBe(0.50m);
        after.TotalKwh.ShouldBe(before.TotalKwh);
    }

    [Fact]
    public void The_same_prices_cost_more_when_consumption_moves_into_the_expensive_hours()
    {
        // 21 kWh either way; the evening customer pays more than the one who runs the dishwasher at night.
        var prices = PricesOf(Monday, h => h is >= 17 and < 21 ? 300m : 60m).ToList();
        var night = DynamicTariffCalculator.Calculate(Profile(Monday, h => h < 4 ? 1.5m : 0.75m), prices);
        var evening = DynamicTariffCalculator.Calculate(Profile(Monday, h => h is >= 17 and < 21 ? 1.5m : 0.75m), prices);

        night.TotalKwh.ShouldBe(evening.TotalKwh);
        evening.SpotCost.ShouldBeGreaterThan(night.SpotCost);
    }

    [Fact]
    public void Negative_prices_lower_the_cost_and_can_make_the_average_negative()
    {
        var cost = DynamicTariffCalculator.Calculate(FakeMeterData.Day(Monday, 0.25m), PricesOf(Monday, h => h < 12 ? -50m : 10m));

        // 12 × −0.05 + 12 × 0.01 = −0.48 EUR for 24 kWh.
        cost.SpotCost.ShouldBe(-0.48m);
        cost.AverageSpotPricePerKwh.ShouldBe(-0.02m);
    }

    [Fact]
    public void On_the_25_hour_day_both_2_oclock_hours_get_their_own_price()
    {
        // 27 October 2030: 02:00–03:00 runs twice, first at +02:00, then at +01:00.
        var day = new DateOnly(2030, 10, 27);
        var values = FakeMeterData.Day(day, 0.25m).ToList();
        var prices = new List<SpotPrice>();
        var start = GermanCalendar.StartOfDay(day);
        for (var i = 0; i < 25; i++)
        {
            // The third hour of the day (i == 2) is the first 02:00, the fourth (i == 3) the repeated one.
            prices.Add(new SpotPrice(start.AddHours(i), i == 3 ? 1_000m : 100m));
        }

        var cost = DynamicTariffCalculator.Calculate(values, prices);

        values.Count.ShouldBe(100);
        cost.TotalKwh.ShouldBe(25m);
        cost.SpotCost.ShouldBe((24m * 0.1m) + 1m);
    }

    [Fact]
    public void Prices_and_values_match_as_instants_whatever_their_offset()
    {
        var values = FakeMeterData.Day(Monday, 0.25m).Select(v => v with { Start = v.Start.ToUniversalTime() });

        var cost = DynamicTariffCalculator.Calculate(values, PricesOf(Monday, _ => 100m));

        cost.SpotCost.ShouldBe(2.40m);
    }

    [Fact]
    public void A_quarter_hour_without_a_spot_price_is_refused()
    {
        var prices = PricesOf(Monday, _ => 100m).Where(p => p.HourStart.Hour != 13);

        Should.Throw<BillingException>(() => DynamicTariffCalculator.Calculate(FakeMeterData.Day(Monday, 0.25m), prices))
            .Message.ShouldContain("no spot price");
    }

    [Fact]
    public void Two_prices_for_one_hour_are_refused()
    {
        var prices = PricesOf(Monday, _ => 100m).ToList();
        prices.Add(prices[5] with { EurPerMwh = 99m });

        Should.Throw<BillingException>(() => DynamicTariffCalculator.Calculate(FakeMeterData.Day(Monday, 0.25m), prices))
            .Message.ShouldContain("two spot prices");
    }

    [Fact]
    public void The_average_is_rounded_to_six_decimals_and_explained_per_day()
    {
        // 1 kWh at 100 EUR/MWh and 2 kWh at 0: 0.10 EUR for 3 kWh, 0.0333… EUR/kWh.
        var start = GermanCalendar.StartOfDay(Monday);
        var values = new[] { new QuarterHourValue(start, 1m), new QuarterHourValue(start.AddHours(1), 2m) };
        var prices = new[] { new SpotPrice(start, 100m), new SpotPrice(start.AddHours(1), 0m) };
        var cost = DynamicTariffCalculator.Calculate(values, prices);

        cost.AverageSpotPricePerKwh.ShouldBe(0.033333m);
        var tree = cost.Explain("Average spot price, June", "2030-06-03 to 2030-06-03");
        tree.Result.ShouldBe(0.033333m);
        tree.Formula.ShouldBe("Spot cost 2030-06-03 to 2030-06-03 ÷ Consumption 2030-06-03 to 2030-06-03, rounded half away from zero to 6 decimals");
        tree.Inputs[0].Inputs.ShouldHaveSingleItem().Label.ShouldBe("Spot cost 2030-06-03");
        tree.Inputs[1].Result.ShouldBe(3m);
    }

    [Fact]
    public void Spot_prices_convert_from_eur_per_mwh_to_eur_per_kwh_exactly()
    {
        new SpotPrice(GermanCalendar.StartOfDay(Monday), 123.45m).EurPerKwh.ShouldBe(0.12345m);
        new SpotPrice(GermanCalendar.StartOfDay(Monday), -0.01m).EurPerKwh.ShouldBe(-0.00001m);
    }

    // One price per hour of a 24-hour day, by local hour.
    internal static IEnumerable<SpotPrice> PricesOf(DateOnly day, Func<int, decimal> eurPerMwhByHour)
    {
        var start = GermanCalendar.StartOfDay(day);
        for (var hour = 0; hour < 24; hour++)
        {
            yield return new SpotPrice(start.AddHours(hour), eurPerMwhByHour(hour));
        }
    }

    // kWh per hour by local hour, spread evenly over its four quarter hours.
    private static IEnumerable<QuarterHourValue> Profile(DateOnly day, Func<int, decimal> kwhPerHour) =>
        FakeMeterData.Day(day, 0m).Select(v => v with { EnergyKwh = kwhPerHour(v.Start.Hour) / 4m });
}
