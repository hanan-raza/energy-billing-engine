using System.Text.Json.Serialization;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Infrastructure;
using EnergyBillingEngine.Infrastructure.Pdf;
using EnergyBillingEngine.Infrastructure.SpotPrices;

var builder = WebApplication.CreateBuilder(args);

var provider = builder.Configuration.GetValue("BillingEngine:Database", DatabaseProvider.SqlServer);
var connectionString = builder.Configuration.GetConnectionString("Billing")
    ?? throw new InvalidOperationException("Connection string 'Billing' is not configured.");
var meterDataService = builder.Configuration.GetValue<Uri>("MeterDataService:BaseUrl")
    ?? throw new InvalidOperationException("MeterDataService:BaseUrl is not configured.");

builder.Services.AddSpotPrices(builder.Configuration.GetSection(SpotPriceGeneratorOptions.Section).Get<SpotPriceGeneratorOptions>() ?? new SpotPriceGeneratorOptions());
builder.Services.AddInfrastructure(provider, connectionString);
builder.Services.AddMeterDataService(meterDataService);
builder.Services.AddInvoicePdf(builder.Configuration.GetSection(InvoicePdfOptions.Section).Get<InvoicePdfOptions>() ?? new InvoicePdfOptions());
builder.Services.AddScoped<BillingService>();

// Enums as names ("BasePrice", "Vat"), so the JSON reads without a lookup table.
builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapControllers();

app.Run();

/// <summary>Entry point; public so the integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program;
