using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure.Persistence;

namespace EnergyBillingEngine.Tests.Integration.GoldenMaster;

/// <summary>One fixed billing scenario: master data, consumption and the moment of the billing run.</summary>
/// <param name="Name">File name of the snapshot.</param>
/// <param name="BillingRun">When the invoice is created; fixes its invoice date.</param>
/// <param name="Seed">Adds tariffs, customer, contract and levy rates; gets a unique-key factory and returns the contract number.</param>
/// <param name="Request">The billing request for the seeded contract number.</param>
/// <param name="QuarterHours">15-minute values for interval billing; empty for meter readings.</param>
internal sealed record GoldenMasterCase(
    string Name,
    DateTimeOffset BillingRun,
    Func<BillingDbContext, Func<string, string>, string> Seed,
    Func<string, BillingRequest> Request,
    IReadOnlyList<QuarterHourValue> QuarterHours)
{
    /// <summary>
    /// Levy rates are global, so each case bills years no other test uses (2043–2046). A rate from another test
    /// in the same year would overlap and fail the calculation.
    /// </summary>
    public static IReadOnlyList<GoldenMasterCase> All { get; } =
    [
        new(
            "household-price-change",
            new DateTimeOffset(2043, 4, 2, 8, 0, 0, TimeSpan.FromHours(2)),
            (db, key) =>
            {
                // A household on a fixed tariff whose prices rise on the 16th, with the full set of electricity levies.
                var basic = new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m));
                var basic2 = new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m));
                var customer = new Customer(key("K-"), "Erika Mustermann");
                var contract = customer.SignContract(key("V-"), "51238696781", basic, new DateOnly(2043, 1, 1));
                contract.ChangeTariff(new DateOnly(2043, 3, 16), basic2);
                db.AddRange(basic, basic2, customer);
                db.Levies.AddRange(Year(2043,
                    (LevyType.NetworkFee, 0.0912m),
                    (LevyType.ConcessionFee, 0.0166m),
                    (LevyType.ElectricityTax, 0.0205m),
                    (LevyType.ChpSurcharge, 0.00277m),
                    (LevyType.OffshoreGridSurcharge, 0.00816m)));
                return contract.ContractNumber;
            },
            contract => new BillingRequest(contract, BillingPeriod.Month(2043, 3), new MeterReadings(10_000m, 10_310.4m)),
            []),

        new(
            "night-tariff-interval-dst",
            new DateTimeOffset(2044, 11, 3, 10, 0, 0, TimeSpan.FromHours(1)),
            (db, key) =>
            {
                // Interval billing with a night band over October, including the 25-hour day of the clock change.
                var night = new Tariff("Night saver", Money.Eur(150m), Money.Eur(0.32m));
                night.AddTimeOfUseBand("NT", new TimeOnly(22, 0), new TimeOnly(6, 0), Money.Eur(0.24m));
                var customer = new Customer(key("K-"), "Jürgen Weiß");
                var contract = customer.SignContract(key("V-"), "41373559241", night, new DateOnly(2044, 1, 1));
                db.AddRange(night, customer);
                db.Levies.AddRange(Year(2044, (LevyType.NetworkFee, 0.095m), (LevyType.ElectricityTax, 0.0205m)));
                return contract.ContractNumber;
            },
            contract => new BillingRequest(contract, BillingPeriod.Month(2044, 10), IntervalData.Instance),
            [.. HouseholdProfile(BillingPeriod.Month(2044, 10))]),

        new(
            "mid-month-start-reduced-vat-levy-change",
            new DateTimeOffset(2046, 2, 3, 9, 15, 0, TimeSpan.FromHours(1)),
            (db, key) =>
            {
                // Supply starts on 10 November; the bill runs over the turn of the year, where the network fee changes.
                // 7 % VAT as for gas in 2022–2024: the rate is per contract.
                var comfort = new Tariff("Comfort", Money.Eur(99m), Money.Eur(0.115m));
                var customer = new Customer(key("K-"), "Max Mustermann");
                var contract = customer.SignContract(
                    key("V-"), "51238696781", comfort, new DateOnly(2045, 11, 10), VatRate.Reduced);
                db.AddRange(comfort, customer);
                db.Levies.AddRange(
                    [.. Year(2045, (LevyType.NetworkFee, 0.0175m), (LevyType.ConcessionFee, 0.0061m)),
                     .. Year(2046, (LevyType.NetworkFee, 0.0189m), (LevyType.ConcessionFee, 0.0061m))]);
                return contract.ContractNumber;
            },
            contract => new BillingRequest(
                contract, new BillingPeriod(new DateOnly(2045, 11, 1), new DateOnly(2046, 1, 31)), new MeterReadings(5_000.5m, 6_234.75m)),
            []),
    ];

    public static GoldenMasterCase Get(string name) => All.Single(c => c.Name == name);

    public override string ToString() => Name;

    private static IEnumerable<Levy> Year(int year, params (LevyType Type, decimal Rate)[] rates) =>
        rates.Select(r => new Levy(r.Type, Money.Eur(r.Rate), new DateOnly(year, 1, 1), new DateOnly(year, 12, 31)));

    // A fixed daily shape by German local hour: low at night, a morning plateau, an evening peak.
    private static IEnumerable<QuarterHourValue> HouseholdProfile(BillingPeriod period)
    {
        for (var day = period.Start; day <= period.End; day = day.AddDays(1))
        {
            for (var start = GermanCalendar.StartOfDay(day); start < GermanCalendar.StartOfDay(day.AddDays(1)); start = start.AddMinutes(15))
            {
                var hour = TimeZoneInfo.ConvertTime(start, GermanCalendar.TimeZone).Hour;
                var kwh = hour switch
                {
                    < 6 => 0.06m,
                    < 17 => 0.11m,
                    < 22 => 0.21m,
                    _ => 0.09m,
                };
                yield return new QuarterHourValue(start, kwh);
            }
        }
    }
}
