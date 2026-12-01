using System.Text.Json.Serialization;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Api.Billing;

/// <summary>
/// One step of an invoice calculation: what the value is, the value, how it was computed and from which inputs.
/// The same shape repeats down the tree; leaves are the prices, readings and days the calculation starts from.
/// </summary>
/// <param name="Label">What the value is, e.g. <c>Base price per day, Basic</c>.</param>
/// <param name="Result">The value.</param>
/// <param name="Unit">Unit of the value, e.g. <c>EUR</c>, <c>kWh</c>, <c>EUR/kWh</c>.</param>
/// <param name="Formula">How the value follows from the inputs, in words; left out for plain inputs.</param>
/// <param name="Inputs">The values it was computed from; empty for plain inputs.</param>
public sealed record CalculationNodeView(
    string Label,
    decimal Result,
    string Unit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Formula,
    IReadOnlyList<CalculationNodeView> Inputs)
{
    /// <summary>The view of a whole tree.</summary>
    public static CalculationNodeView From(CalculationNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new CalculationNodeView(node.Label, node.Result, node.Unit, node.Formula, [.. node.Inputs.Select(From)]);
    }
}
