using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure.Persistence.Conversions;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Persistence;

public sealed class CalculationJsonTests
{
    private static readonly CalculationNode Tree = CalculationNode.Computed(
        "Base price per day, Basic", 0.328767m, "EUR/day", "Base price per year, Basic ÷ Days per year, rounded half away from zero to 6 decimals",
        CalculationNode.Input("Base price per year, Basic", 120m, "EUR/year"),
        CalculationNode.Input("Days per year", 365m, "days"));

    [Fact]
    public void A_tree_survives_the_round_trip_unchanged()
    {
        CalculationJson.Deserialize(CalculationJson.Serialize(Tree)).ShouldBe(Tree);
    }

    [Fact]
    public void Decimals_keep_every_digit()
    {
        var node = CalculationNode.Input("Consumption", 483.87097m, "kWh");

        CalculationJson.Deserialize(CalculationJson.Serialize(node)).Result.ShouldBe(483.87097m);
    }

    [Fact]
    public void The_stored_json_stays_readable()
    {
        var json = CalculationJson.Serialize(Tree);

        json.ShouldContain("\"label\":\"Base price per day, Basic\"");
        json.ShouldContain("÷");
        json.ShouldContain("\"result\":0.328767");

        // Leaves carry no formula property at all.
        json.ShouldContain("{\"label\":\"Days per year\",\"result\":365,\"unit\":\"days\",\"inputs\":[]}");
    }

    [Fact]
    public void Trees_compare_by_content()
    {
        var copy = CalculationNode.Computed(
            "Base price per day, Basic", 0.328767m, "EUR/day", Tree.Formula!,
            CalculationNode.Input("Base price per year, Basic", 120m, "EUR/year"),
            CalculationNode.Input("Days per year", 365m, "days"));

        copy.ShouldBe(Tree);
        copy.ShouldNotBe(CalculationNode.Computed(
            "Base price per day, Basic", 0.328767m, "EUR/day", Tree.Formula!,
            CalculationNode.Input("Base price per year, Basic", 121m, "EUR/year"),
            CalculationNode.Input("Days per year", 365m, "days")));
    }
}
