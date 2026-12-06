using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration.GoldenMaster;

/// <summary>
/// Golden-master tests: fixed scenarios billed by the real service and store, compared with invoice snapshots in
/// <c>tests/TestData/golden-master</c>. Both databases are held to the same files, so their results must be identical.
/// </summary>
/// <remarks>
/// The unit tests check single rules; these catch any change to a finished invoice, intended or not, down to the
/// last line of the calculation tree. An intended change shows up as a snapshot diff in the pull request.
/// </remarks>
public abstract class GoldenMasterTests(DatabaseFixture database) : IntegrationTestBase(database)
{
    public static TheoryData<string> Cases { get; } = new(GoldenMasterCase.All.Select(c => c.Name));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task The_invoice_matches_its_golden_master(string name)
    {
        var scenario = GoldenMasterCase.Get(name);
        string contractNumber;
        await using (var setup = NewContext())
        {
            contractNumber = scenario.Seed(setup, UniqueKey);
            await setup.SaveChangesAsync();
        }

        var billed = await BillAsync(scenario, contractNumber);

        // Compared after a round trip through the database, so a column that rounds or truncates shows up here.
        await using var read = NewContext();
        var saved = await read.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == billed.Id);
        var snapshot = InvoiceSnapshot.Of(saved);
        snapshot.ShouldBe(InvoiceSnapshot.Of(billed), "the saved invoice must read back as it was billed");
        Snapshot.Match(name, snapshot);
    }

    private async Task<Invoice> BillAsync(GoldenMasterCase scenario, string contractNumber)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(new FixedTime(scenario.BillingRun))
            .AddInfrastructure(Provider, ConnectionString)
            .AddSingleton<IMeterDataSource>(new FixedMeterData(scenario.QuarterHours))
            .AddScoped<BillingService>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BillingService>().BillAsync(scenario.Request(contractNumber));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private sealed class FixedMeterData(IReadOnlyList<QuarterHourValue> values) : IMeterDataSource
    {
        public Task<IReadOnlyList<QuarterHourValue>> GetQuarterHoursAsync(string marketLocationId, BillingPeriod period, CancellationToken cancellationToken) =>
            Task.FromResult(values);
    }
}

[Collection(SqlServerTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "SqlServer")]
public sealed class SqlServerGoldenMasterTests(SqlServerDatabase database) : GoldenMasterTests(database);

[Collection(OracleTests.Name)]
[Trait("Category", "Integration")]
[Trait("Database", "Oracle")]
public sealed class OracleGoldenMasterTests(OracleDatabase database) : GoldenMasterTests(database);
