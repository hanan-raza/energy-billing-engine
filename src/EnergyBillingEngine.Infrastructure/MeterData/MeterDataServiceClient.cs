using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Infrastructure.MeterData;

/// <summary>Reads quarter-hour values from meter-data-service (<c>GET /api/market-locations/{id}/measurements</c>).</summary>
internal sealed class MeterDataServiceClient(HttpClient http) : IMeterDataSource
{
    /// <summary>Longest period meter-data-service returns at quarter-hour granularity.</summary>
    public const int MaxDaysPerRequest = 31;

    public async Task<IReadOnlyList<QuarterHourValue>> GetQuarterHoursAsync(
        string marketLocationId, BillingPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);

        var values = new List<QuarterHourValue>();
        for (var from = period.Start; from <= period.End; from = from.AddDays(MaxDaysPerRequest))
        {
            var lastDay = from.AddDays(MaxDaysPerRequest - 1);
            var to = lastDay < period.End ? lastDay : period.End;
            var uri = string.Create(CultureInfo.InvariantCulture,
                $"api/market-locations/{Uri.EscapeDataString(marketLocationId)}/measurements?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&granularity=QuarterHour");

            using var response = await http.GetAsync(new Uri(uri, UriKind.Relative), cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new BillingException($"Market location {marketLocationId} is unknown to meter-data-service.");
            }

            response.EnsureSuccessStatusCode();
            var series = await response.Content.ReadFromJsonAsync<SeriesDto>(JsonSerializerOptions.Web, cancellationToken)
                ?? throw new BillingException("meter-data-service returned an empty response.");
            values.AddRange(series.Points.Select(p => new QuarterHourValue(p.Start, p.EnergyKwh)));
        }

        return values;
    }

    // Only the fields billing needs; status and substitution details stay in meter-data-service.
    private sealed record SeriesDto(IReadOnlyList<PointDto> Points);

    private sealed record PointDto(DateTimeOffset Start, decimal EnergyKwh);
}
