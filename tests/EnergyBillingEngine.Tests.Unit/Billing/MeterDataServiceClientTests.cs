using System.Net;
using System.Text;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure.MeterData;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Billing;

public sealed class MeterDataServiceClientTests
{
    [Fact]
    public async Task Long_periods_are_fetched_in_chunks_of_31_days()
    {
        var handler = new RecordingHandler(_ => Json("""{ "points": [] }"""));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://meter-data/") };

        await new MeterDataServiceClient(http).GetQuarterHoursAsync(
            "51238696781", new BillingPeriod(new DateOnly(2030, 1, 1), new DateOnly(2030, 3, 5)), CancellationToken.None);

        handler.Requests.ShouldBe(
        [
            "http://meter-data/api/market-locations/51238696781/measurements?from=2030-01-01&to=2030-01-31&granularity=QuarterHour",
            "http://meter-data/api/market-locations/51238696781/measurements?from=2030-02-01&to=2030-03-03&granularity=QuarterHour",
            "http://meter-data/api/market-locations/51238696781/measurements?from=2030-03-04&to=2030-03-05&granularity=QuarterHour",
        ]);
    }

    [Fact]
    public async Task Points_are_read_with_their_offset_and_exact_decimals()
    {
        // The shape meter-data-service returns; fields billing does not need are ignored.
        var handler = new RecordingHandler(_ => Json("""
            {
              "marketLocationId": "51238696781", "obisCode": "1-0:1.29.0", "granularity": "QuarterHour",
              "points": [
                { "start": "2030-03-31T01:45:00+01:00", "end": "2030-03-31T03:00:00+02:00", "energyKwh": 0.12345,
                  "intervals": 1, "measuredIntervals": 0, "status": "Estimated", "substitution": null }
              ]
            }
            """));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://meter-data/") };

        var values = await new MeterDataServiceClient(http).GetQuarterHoursAsync(
            "51238696781", new BillingPeriod(new DateOnly(2030, 3, 31), new DateOnly(2030, 3, 31)), CancellationToken.None);

        values.ShouldBe([new QuarterHourValue(new DateTimeOffset(2030, 3, 31, 1, 45, 0, TimeSpan.FromHours(1)), 0.12345m)]);
    }

    [Fact]
    public async Task An_unknown_market_location_is_a_billing_error()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://meter-data/") };

        await Should.ThrowAsync<BillingException>(() => new MeterDataServiceClient(http).GetQuarterHoursAsync(
            "51238696781", BillingPeriod.Month(2030, 3), CancellationToken.None));
    }

    [Fact]
    public async Task Server_errors_are_not_hidden()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://meter-data/") };

        await Should.ThrowAsync<HttpRequestException>(() => new MeterDataServiceClient(http).GetQuarterHoursAsync(
            "51238696781", BillingPeriod.Month(2030, 3), CancellationToken.None));
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(respond(request));
        }
    }
}
