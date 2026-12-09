using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure.SpotPrices;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.SpotPrices;

public sealed class SpotPriceGeneratorTests
{
    private readonly SpotPriceGenerator _generator = new(new SpotPriceGeneratorOptions());

    [Theory]
    [InlineData(2030, 3, 31, 23)]
    [InlineData(2030, 6, 3, 24)]
    [InlineData(2030, 10, 27, 25)]
    public void There_is_one_price_per_german_hour(int year, int month, int day, int hours)
    {
        var date = new DateOnly(year, month, day);

        var prices = _generator.Generate(new BillingPeriod(date, date));

        prices.Count.ShouldBe(hours);
        prices.Select(p => p.HourStart.UtcDateTime).ShouldBeUnique();
        prices[0].HourStart.ShouldBe(GermanCalendar.StartOfDay(date));
    }

    [Fact]
    public void The_same_seed_gives_the_same_prices_whatever_range_is_requested()
    {
        var october = _generator.Generate(BillingPeriod.Month(2030, 10));
        var year = _generator.Generate(BillingPeriod.Year(2030));
        var again = new SpotPriceGenerator(new SpotPriceGeneratorOptions()).Generate(BillingPeriod.Month(2030, 10));

        // Billing October alone or as part of the year must price it the same.
        year.Where(p => p.HourStart >= october[0].HourStart && p.HourStart <= october[^1].HourStart).ShouldBe(october);
        again.ShouldBe(october);
    }

    [Fact]
    public void Another_seed_gives_other_prices()
    {
        var other = new SpotPriceGenerator(new SpotPriceGeneratorOptions { Seed = 7 }).Generate(BillingPeriod.Month(2030, 10));

        other.Select(p => p.EurPerMwh).ShouldNotBe(_generator.Generate(BillingPeriod.Month(2030, 10)).Select(p => p.EurPerMwh));
    }

    [Fact]
    public void A_higher_base_raises_every_hour_by_exactly_that_amount()
    {
        var month = BillingPeriod.Month(2030, 10);
        var higher = new SpotPriceGenerator(new SpotPriceGeneratorOptions { BaseEurPerMwh = 95m }).Generate(month);

        higher.Zip(_generator.Generate(month)).ShouldAllBe(p => p.First.EurPerMwh - p.Second.EurPerMwh == 10m);
    }

    [Fact]
    public void Prices_stay_within_base_shape_and_variation_with_two_decimals()
    {
        var prices = _generator.Generate(BillingPeriod.Year(2030));

        // Base 85, shape −30 … +30 (weekend night −20 − 10, weekday evening +30), variation ±25.
        prices.ShouldAllBe(p => p.EurPerMwh >= 85m - 30m - 25m && p.EurPerMwh <= 85m + 30m + 25m);
        prices.ShouldAllBe(p => decimal.Round(p.EurPerMwh, 2) == p.EurPerMwh);
        prices.Select(p => p.EurPerMwh).Distinct().Count().ShouldBeGreaterThan(1_000);
    }

    [Fact]
    public void Evenings_cost_more_than_nights_on_average()
    {
        var prices = _generator.Generate(BillingPeriod.Year(2030))
            .Select(p => (Hour: TimeZoneInfo.ConvertTime(p.HourStart, GermanCalendar.TimeZone).Hour, p.EurPerMwh))
            .ToList();

        prices.Where(p => p.Hour is >= 16 and < 21).Average(p => p.EurPerMwh)
            .ShouldBeGreaterThan(prices.Where(p => p.Hour < 6).Average(p => p.EurPerMwh) + 40m);
    }

    [Fact]
    public void A_low_base_with_high_variation_gives_negative_hours_as_on_the_real_market()
    {
        var prices = new SpotPriceGenerator(new SpotPriceGeneratorOptions { BaseEurPerMwh = 10m, VariationEurPerMwh = 40m })
            .Generate(BillingPeriod.Month(2030, 5));

        prices.ShouldContain(p => p.EurPerMwh < 0m);
    }
}
