using EnergyBillingEngine.Domain;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Domain;

public sealed class ContractTariffHistoryTests
{
    private static readonly Tariff Basic = new("Basic", Money.Eur(120m), Money.Eur(0.30m));
    private static readonly Tariff Basic2027 = new("Basic 2027", Money.Eur(132m), Money.Eur(0.33m));
    private static readonly Tariff Green = new("Green", Money.Eur(144m), Money.Eur(0.36m));

    private static Contract NewContract() =>
        new Customer("K-1001", "Erika Mustermann").SignContract("V-2001", "51238696781", Basic, new DateOnly(2026, 3, 1));

    [Fact]
    public void The_history_starts_with_the_signed_tariff()
    {
        NewContract().TariffHistory.ShouldBe([new TariffChange(new DateOnly(2026, 3, 1), Basic)]);
    }

    [Theory]
    [InlineData("2026-01-15", "Basic")] // before the start of supply: the signed tariff
    [InlineData("2026-03-01", "Basic")]
    [InlineData("2026-12-31", "Basic")] // the day before a change
    [InlineData("2027-01-01", "Basic 2027")] // the change takes effect at the start of its day
    [InlineData("2027-05-31", "Basic 2027")]
    [InlineData("2027-06-01", "Green")]
    [InlineData("2030-01-01", "Green")]
    public void The_tariff_on_a_day_is_the_latest_change_on_or_before_it(string day, string expected)
    {
        var contract = NewContract();
        contract.ChangeTariff(new DateOnly(2027, 6, 1), Green);
        contract.ChangeTariff(new DateOnly(2027, 1, 1), Basic2027);

        contract.TariffOn(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture)).Name.ShouldBe(expected);
    }

    [Fact]
    public void Changes_appear_in_date_order_whatever_order_they_were_agreed_in()
    {
        var contract = NewContract();
        contract.ChangeTariff(new DateOnly(2027, 6, 1), Green);
        contract.ChangeTariff(new DateOnly(2027, 1, 1), Basic2027);

        contract.TariffHistory.Select(c => (c.EffectiveFrom, c.Tariff.Name)).ShouldBe(
        [
            (new DateOnly(2026, 3, 1), "Basic"),
            (new DateOnly(2027, 1, 1), "Basic 2027"),
            (new DateOnly(2027, 6, 1), "Green"),
        ]);
    }

    [Fact]
    public void The_history_feeds_the_period_splitter()
    {
        var contract = NewContract();
        contract.ChangeTariff(new DateOnly(2027, 1, 15), Basic2027);

        PeriodSplitter.Split(BillingPeriod.Month(2027, 1), contract.TariffHistory)
            .Select(p => (p.Days, p.Tariff.Name)).ShouldBe([(14, "Basic"), (17, "Basic 2027")]);
    }

    [Theory]
    [InlineData("2026-03-01")]
    [InlineData("2026-02-15")]
    public void A_change_must_take_effect_after_the_start_of_supply(string day)
    {
        Should.Throw<ArgumentException>(() => NewContract().ChangeTariff(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), Green));
    }

    [Fact]
    public void Two_changes_on_one_day_are_refused()
    {
        var contract = NewContract();
        contract.ChangeTariff(new DateOnly(2027, 1, 1), Basic2027);

        Should.Throw<ArgumentException>(() => contract.ChangeTariff(new DateOnly(2027, 1, 1), Green));
    }

    [Fact]
    public void A_change_after_the_end_of_supply_is_refused()
    {
        var contract = NewContract();
        contract.Terminate(new DateOnly(2026, 12, 31));

        Should.Throw<ArgumentException>(() => contract.ChangeTariff(new DateOnly(2027, 1, 1), Basic2027));
    }

    [Fact]
    public void Ending_supply_before_an_agreed_change_is_refused()
    {
        var contract = NewContract();
        contract.ChangeTariff(new DateOnly(2027, 1, 1), Basic2027);

        Should.Throw<InvalidOperationException>(() => contract.Terminate(new DateOnly(2026, 12, 31)));
        Should.NotThrow(() => contract.Terminate(new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void Supplied_days_are_the_part_of_the_period_within_the_contract()
    {
        var contract = NewContract();
        contract.Terminate(new DateOnly(2026, 12, 10));

        contract.SuppliedDaysOf(BillingPeriod.Month(2026, 3)).ShouldBe(BillingPeriod.Month(2026, 3));
        contract.SuppliedDaysOf(new BillingPeriod(new DateOnly(2026, 2, 15), new DateOnly(2026, 3, 9)))
            .ShouldBe(new BillingPeriod(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 9)));
        contract.SuppliedDaysOf(BillingPeriod.Month(2026, 12))
            .ShouldBe(new BillingPeriod(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10)));
        contract.SuppliedDaysOf(BillingPeriod.Month(2026, 2)).ShouldBeNull();
    }
}
