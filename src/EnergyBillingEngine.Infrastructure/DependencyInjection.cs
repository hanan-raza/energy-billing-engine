using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Infrastructure.MeterData;
using EnergyBillingEngine.Infrastructure.Pdf;
using EnergyBillingEngine.Infrastructure.Persistence;
using EnergyBillingEngine.Infrastructure.SpotPrices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Oracle.EntityFrameworkCore.Infrastructure;

namespace EnergyBillingEngine.Infrastructure;

/// <summary>Service registration for the infrastructure layer.</summary>
public static class DependencyInjection
{
    /// <summary>Registers the <see cref="BillingDbContext"/> on the given database and the billing store on top of it.</summary>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty.</exception>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services, DatabaseProvider provider, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<BillingDbContext>(options => options.UseBillingStore(provider, connectionString));
        services.AddScoped<IBillingStore, EfBillingStore>();

        // The clock that dates invoices; TryAdd so a host or test can register a fixed one first.
        services.TryAddSingleton(TimeProvider.System);

        // Synthetic day-ahead prices until a market data feed exists; TryAdd so AddSpotPrices or a test can replace them.
        services.TryAddSingleton(new SpotPriceGenerator(new SpotPriceGeneratorOptions()));
        services.TryAddSingleton<ISpotPriceSource, SyntheticSpotPriceSource>();
        return services;
    }

    /// <summary>Registers synthetic spot prices with the given settings; call before <see cref="AddInfrastructure"/>.</summary>
    public static IServiceCollection AddSpotPrices(this IServiceCollection services, SpotPriceGeneratorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(new SpotPriceGenerator(options));
        services.AddSingleton<ISpotPriceSource, SyntheticSpotPriceSource>();
        return services;
    }

    /// <summary>Registers the HTTP client for the 15-minute values of meter-data-service.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="baseAddress">Root URL of meter-data-service, e.g. <c>http://localhost:5227/</c>.</param>
    public static IServiceCollection AddMeterDataService(this IServiceCollection services, Uri baseAddress)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);

        services.AddHttpClient<IMeterDataSource, MeterDataServiceClient>(http => http.BaseAddress = baseAddress);
        return services;
    }

    /// <summary>Registers the QuestPDF invoice renderer with the issuer printed on every invoice.</summary>
    public static IServiceCollection AddInvoicePdf(this IServiceCollection services, InvoicePdfOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        services.AddSingleton<IInvoicePdfRenderer>(new InvoicePdfRenderer(options));
        return services;
    }

    /// <summary>
    /// Single place for provider settings, so the app, the EF tools and the tests build the same model.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="provider"/> is unknown.</exception>
    public static TBuilder UseBillingStore<TBuilder>(this TBuilder options, DatabaseProvider provider, string connectionString)
        where TBuilder : DbContextOptionsBuilder
    {
        ArgumentNullException.ThrowIfNull(options);

        // Migrations are provider-specific SQL; each provider reads them from its own assembly.
        var migrations = MigrationsAssembly(provider);
        _ = provider switch
        {
            DatabaseProvider.SqlServer => options.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrations)),

            // Pinned to 23ai, the version of the compose image and the test container, so the generated
            // SQL does not depend on which server the tools happen to reach.
            DatabaseProvider.Oracle => options.UseOracle(connectionString, oracle => oracle
                .MigrationsAssembly(migrations)
                .UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23)),

            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown database provider."),
        };
        return options;
    }

    /// <summary>Name of the assembly holding the migrations of <paramref name="provider"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="provider"/> is unknown.</exception>
    public static string MigrationsAssembly(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.SqlServer => "EnergyBillingEngine.Migrations.SqlServer",
        DatabaseProvider.Oracle => "EnergyBillingEngine.Migrations.Oracle",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown database provider."),
    };
}
