namespace EnergyBillingEngine.Domain;

/// <summary>
/// One step of an invoice calculation: a value with what it means, how it was computed and from which inputs.
/// Leaves are the facts the calculation starts from (prices, readings, days); the root of a line is its amount.
/// </summary>
/// <remarks>
/// The tree is built from the same numbers the invoice uses, and <see cref="Invoice.AddLine"/> refuses a tree
/// whose quantity or price differs from the line, so the explanation cannot drift from the bill.
/// </remarks>
public sealed record CalculationNode
{
    /// <summary>Creates a node.</summary>
    /// <param name="label">What the value is, e.g. <c>Base price per day, Basic</c>.</param>
    /// <param name="result">The value.</param>
    /// <param name="unit">Unit of <paramref name="result"/>, e.g. <c>EUR</c>, <c>kWh</c>, <c>EUR/kWh</c>.</param>
    /// <param name="formula">How the value follows from <paramref name="inputs"/>, in words; <c>null</c> for a plain input.</param>
    /// <param name="inputs">The values it was computed from.</param>
    /// <exception cref="ArgumentException">The label or unit is empty, or inputs are given without a formula.</exception>
    public CalculationNode(string label, decimal result, string unit, string? formula = null, IReadOnlyList<CalculationNode>? inputs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        if (formula is null && inputs is { Count: > 0 })
        {
            throw new ArgumentException("A node computed from inputs needs a formula.", nameof(formula));
        }

        Label = label;
        Result = result;
        Unit = unit;
        Formula = formula;
        Inputs = inputs ?? [];
    }

    /// <summary>What the value is.</summary>
    public string Label { get; }

    /// <summary>The value.</summary>
    public decimal Result { get; }

    /// <summary>Unit of <see cref="Result"/>.</summary>
    public string Unit { get; }

    /// <summary>How the value follows from <see cref="Inputs"/>; <c>null</c> for a plain input.</summary>
    public string? Formula { get; }

    /// <summary>The values this one was computed from; empty for a leaf.</summary>
    public IReadOnlyList<CalculationNode> Inputs { get; }

    /// <summary>A plain input such as a price or a meter reading.</summary>
    public static CalculationNode Input(string label, decimal value, string unit) => new(label, value, unit);

    /// <summary>A computed value.</summary>
    public static CalculationNode Computed(string label, decimal result, string unit, string formula, params CalculationNode[] inputs) =>
        new(label, result, unit, formula, inputs);

    /// <summary>This node and all nodes below it, depth first.</summary>
    public IEnumerable<CalculationNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var node in Inputs.SelectMany(i => i.DescendantsAndSelf()))
        {
            yield return node;
        }
    }

    /// <summary>Two trees are equal when every node has the same label, result, unit, formula and inputs.</summary>
    public bool Equals(CalculationNode? other) =>
        other is not null
        && Label == other.Label
        && Result == other.Result
        && Unit == other.Unit
        && Formula == other.Formula
        && Inputs.SequenceEqual(other.Inputs);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Label, Result, Unit, Formula, Inputs.Count);
}
