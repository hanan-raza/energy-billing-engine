using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Billing;

public sealed class BillingServiceTests
{
    private const string MaLo = "51238696781";

    private readonly InMemoryBillingStore _store = new();
    private readonly FakeMeterData _meterData = new();
    private readonly BillingService _service;

    public BillingServiceTests()
    {
        _service = new BillingService(_store, _meterData, new FakeSpotPrices(), FixedTime.April2, NullLogger<BillingService>.Instance);
    }

    [Fact]
    public async Task Meter_readings_across_a_price_change_give_the_expected_totals()
    {
        var contract = Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        contract.ChangeTariff(new DateOnly(2030, 3, 16), new Tariff("Basic 2", Money.Eur(132m), Money.Eur(0.33m)));
        _store.Levies.AddRange(
            new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 1, 1)),
            new Levy(LevyType.ElectricityTax, Money.Eur(0.0205m), new DateOnly(2030, 1, 1)));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(10_000m, 10_310m)));

        // 310 kWh over 15 + 16 days → 150 + 160 kWh. Base price 120/365 = 0.328767, 132/365 = 0.361644 per day.
        invoice.Lines.Select(l => (l.Type, l.Quantity, l.UnitPrice.Amount, l.Amount.Amount)).ShouldBe(
        [
            (InvoiceLineType.BasePrice, 15m, 0.328767m, 4.93m),   // 4.931505
            (InvoiceLineType.Energy, 150m, 0.30m, 45.00m),
            (InvoiceLineType.BasePrice, 16m, 0.361644m, 5.79m),   // 5.786304
            (InvoiceLineType.Energy, 160m, 0.33m, 52.80m),
            (InvoiceLineType.Levy, 310m, 0.09m, 27.90m),
            (InvoiceLineType.Levy, 310m, 0.0205m, 6.36m),         // 6.355
            (InvoiceLineType.Vat, 142.78m, 0.19m, 27.13m),        // 27.1282
        ]);
        invoice.NetTotal.ShouldBe(Money.Eur(142.78m));
        invoice.GrossTotal.ShouldBe(Money.Eur(169.91m));
        invoice.Lines[0].Description.ShouldBe("Base price Basic, 2030-03-01 to 2030-03-15");
        invoice.Lines[4].Description.ShouldBe("Network fee, 2030-03-01 to 2030-03-31");
        _store.Invoices.ShouldBe([invoice]);
    }

    [Fact]
    public async Task Interval_data_on_the_23_hour_day_prices_each_quarter_hour_in_its_band()
    {
        var tariff = new Tariff("Night saver", Money.Eur(120m), Money.Eur(0.30m));
        tariff.AddTimeOfUseBand("NT", new TimeOnly(22, 0), new TimeOnly(6, 0), Money.Eur(0.22m));
        Sign(new DateOnly(2030, 1, 1), tariff);
        var day = new DateOnly(2030, 3, 31);
        _meterData.Values.AddRange(FakeMeterData.Day(day, 0.25m));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(day, day), IntervalData.Instance));

        // 92 quarter hours; 02:00–03:00 does not exist. Night: 00–02, 03–06, 22–24 = 7 h = 28 values = 7 kWh.
        invoice.Lines.Select(l => (l.Description, l.Quantity, l.Amount.Amount)).ShouldBe(
        [
            ("Base price Night saver, 2030-03-31 to 2030-03-31", 1m, 0.33m),
            ("Energy Night saver, 2030-03-31 to 2030-03-31", 16m, 4.80m),
            ("Energy NT Night saver, 2030-03-31 to 2030-03-31", 7m, 1.54m),
            ("VAT 19 %", 6.67m, 1.27m),                           // 1.2673
        ]);
        invoice.GrossTotal.ShouldBe(Money.Eur(7.94m));
    }

    [Fact]
    public async Task On_the_25_hour_day_both_2_oclock_hours_get_the_night_price()
    {
        var tariff = new Tariff("Night saver", Money.Eur(120m), Money.Eur(0.30m));
        tariff.AddTimeOfUseBand("NT", new TimeOnly(22, 0), new TimeOnly(6, 0), Money.Eur(0.22m));
        Sign(new DateOnly(2030, 1, 1), tariff);
        var day = new DateOnly(2030, 10, 27);
        _meterData.Values.AddRange(FakeMeterData.Day(day, 0.25m));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(day, day), IntervalData.Instance));

        // 100 quarter hours; night 00–06 (7 h with the repeated 02:00 hour) + 22–24 (2 h) = 36 values = 9 kWh.
        var energy = invoice.Lines.Where(l => l.Type == InvoiceLineType.Energy).Select(l => l.Quantity).ToList();
        energy.ShouldBe([16m, 9m]);
        energy.Sum().ShouldBe(25m);
    }

    [Fact]
    public async Task Interval_data_follows_a_tariff_change_to_the_quarter_hour()
    {
        var contract = Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        contract.ChangeTariff(new DateOnly(2030, 6, 2), new Tariff("Basic 2", Money.Eur(120m), Money.Eur(0.40m)));
        _meterData.Values.AddRange(FakeMeterData.Day(new DateOnly(2030, 6, 1), 0.10m));
        _meterData.Values.AddRange(FakeMeterData.Day(new DateOnly(2030, 6, 2), 0.20m));

        var invoice = await _service.BillAsync(new BillingRequest(
            "V-2001", new BillingPeriod(new DateOnly(2030, 6, 1), new DateOnly(2030, 6, 2)), IntervalData.Instance));

        // Real values per day instead of a share by days: 9.6 kWh at 0.30, 19.2 kWh at 0.40.
        invoice.Lines.Where(l => l.Type == InvoiceLineType.Energy).Select(l => (l.Quantity, l.UnitPrice.Amount))
            .ShouldBe([(9.6m, 0.30m), (19.2m, 0.40m)]);
    }

    [Fact]
    public async Task A_contract_that_starts_mid_month_is_billed_from_its_first_day()
    {
        Sign(new DateOnly(2030, 3, 10), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)));

        invoice.Period.ShouldBe(new BillingPeriod(new DateOnly(2030, 3, 10), new DateOnly(2030, 3, 31)));
        invoice.Lines[0].Quantity.ShouldBe(22m);
    }

    [Fact]
    public async Task The_reduced_vat_rate_of_the_contract_is_applied()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(0m), Money.Eur(0.30m)), VatRate.Reduced);

        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)));

        invoice.VatTotal.ShouldBe(Money.Eur(2.10m));
        invoice.Lines[^1].Description.ShouldBe("VAT 7 %");
    }

    [Fact]
    public async Task A_missing_quarter_hour_stops_the_billing_and_names_it()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        var day = new DateOnly(2030, 6, 1);
        _meterData.Values.AddRange(FakeMeterData.Day(day, 0.1m).Where(v => v.Start.Hour != 13 || v.Start.Minute != 15));

        var ex = await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(day, day), IntervalData.Instance)));

        ex.Message.ShouldBe("1 of 96 quarter hours are missing, the first at 2030-06-01 13:15 +02:00.");
        _store.Invoices.ShouldBeEmpty();
    }

    [Fact]
    public async Task Duplicate_or_foreign_quarter_hours_are_refused()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        var day = new DateOnly(2030, 6, 1);
        var values = FakeMeterData.Day(day, 0.1m).ToList();

        _meterData.Values.AddRange([.. values, values[5]]);
        await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(day, day), IntervalData.Instance)));

        _meterData.Values.Clear();
        _meterData.Values.AddRange([.. values.Skip(1), new QuarterHourValue(values[0].Start.AddMinutes(5), 0.1m)]);
        await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", new BillingPeriod(day, day), IntervalData.Instance)));
    }

    [Fact]
    public async Task The_same_days_cannot_be_billed_twice()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)));

        await Should.ThrowAsync<BillingException>(() => _service.BillAsync(new BillingRequest(
            "V-2001", new BillingPeriod(new DateOnly(2030, 3, 31), new DateOnly(2030, 4, 30)), new MeterReadings(100m, 200m))));
        _store.Invoices.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_time_of_use_tariff_cannot_be_billed_from_two_readings()
    {
        var tariff = new Tariff("Night saver", Money.Eur(120m), Money.Eur(0.30m));
        tariff.AddTimeOfUseBand("NT", new TimeOnly(22, 0), new TimeOnly(6, 0), Money.Eur(0.22m));
        Sign(new DateOnly(2030, 1, 1), tariff);

        (await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)))))
            .Message.ShouldContain("interval data");
    }

    [Fact]
    public async Task Requests_that_cannot_be_billed_are_refused_in_business_terms()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        _store.Levies.Add(new Levy(LevyType.NetworkFee, Money.Eur(0.09m), new DateOnly(2030, 3, 5)));

        await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-9999", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m))));
        await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2029, 12), new MeterReadings(0m, 100m))));
        await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 2), new MeterReadings(100m, 50m))));

        // The network fee starts on 5 March: 1–4 March have no rate.
        (await Should.ThrowAsync<BillingException>(() =>
            _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)))))
            .Message.ShouldContain("2030-03-01");

        _store.Invoices.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_billed_invoice_is_issued_on_the_german_day_of_the_billing_run()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        var lateEvening = new BillingService(_store, _meterData, new FakeSpotPrices(), new FixedTime(new DateTimeOffset(2030, 3, 31, 22, 30, 0, TimeSpan.Zero)), NullLogger<BillingService>.Instance);

        var invoice = await lateEvening.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)));

        // 22:30 UTC is 00:30 on 1 April in German summer time.
        invoice.Status.ShouldBe(InvoiceStatus.Issued);
        invoice.IssuedOn.ShouldBe(new DateOnly(2030, 4, 1));
    }

    [Fact]
    public async Task Cancelling_saves_a_credit_note_and_frees_the_period_for_a_corrected_invoice()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        var march = BillingPeriod.Month(2030, 3);
        var wrong = await _service.BillAsync(new BillingRequest("V-2001", march, new MeterReadings(0m, 1_000m)));

        var creditNote = await _service.CancelAsync(wrong.Id);
        var corrected = await _service.BillAsync(new BillingRequest("V-2001", march, new MeterReadings(0m, 100m)));

        creditNote.ShouldNotBeNull();
        creditNote.InvoiceNumber.ShouldBe("R-0000000002");
        creditNote.IssuedOn.ShouldBe(new DateOnly(2030, 4, 2));
        creditNote.GrossTotal.ShouldBe(-wrong.GrossTotal);
        wrong.Status.ShouldBe(InvoiceStatus.Cancelled);
        corrected.InvoiceNumber.ShouldBe("R-0000000003");
        _store.Invoices.ShouldBe([wrong, creditNote, corrected]);
    }

    [Fact]
    public async Task A_refused_cancellation_draws_no_number()
    {
        Sign(new DateOnly(2030, 1, 1), new Tariff("Basic", Money.Eur(120m), Money.Eur(0.30m)));
        var invoice = await _service.BillAsync(new BillingRequest("V-2001", BillingPeriod.Month(2030, 3), new MeterReadings(0m, 100m)));
        var creditNote = await _service.CancelAsync(invoice.Id);

        await Should.ThrowAsync<InvoiceStatusException>(() => _service.CancelAsync(invoice.Id));
        await Should.ThrowAsync<InvoiceStatusException>(() => _service.CancelAsync(creditNote!.Id));

        (await _store.NextInvoiceNumberAsync(CancellationToken.None)).ShouldBe("R-0000000003");
        _store.Invoices.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Cancelling_an_unknown_invoice_returns_null()
    {
        (await _service.CancelAsync(Guid.NewGuid())).ShouldBeNull();
    }

    private Contract Sign(DateOnly start, Tariff tariff, VatRate? vatRate = null)
    {
        var contract = new Customer("K-1001", "Erika Mustermann").SignContract("V-2001", MaLo, tariff, start, vatRate);
        _store.Contracts.Add(contract);
        return contract;
    }
}
