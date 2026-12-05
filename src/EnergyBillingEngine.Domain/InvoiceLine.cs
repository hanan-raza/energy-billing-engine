namespace EnergyBillingEngine.Domain;

/// <summary>One line of an invoice (Rechnungsposition): quantity × unit price, rounded to cents.</summary>
public sealed class InvoiceLine
{
    /// <summary>Maximum length of <see cref="Description"/>.</summary>
    public const int DescriptionMaxLength = 200;

    /// <summary>Maximum length of <see cref="Unit"/>.</summary>
    public const int UnitMaxLength = 10;

    internal InvoiceLine(
        int position, InvoiceLineType type, string description, decimal quantity, string unit, Money unitPrice,
        CalculationNode? quantityTrace = null, CalculationNode? unitPriceTrace = null)
    {
        Position = position;
        ArgumentNullException.ThrowIfNull(unitPrice);
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown invoice line type.");
        }

        Precision.EnsurePrice(unitPrice, nameof(unitPrice));
        Precision.EnsureQuantity(quantity, nameof(quantity));

        Type = type;
        Description = Text.Required(description, DescriptionMaxLength, nameof(description));
        Quantity = quantity;
        Unit = Text.Required(unit, UnitMaxLength, nameof(unit));
        UnitPrice = unitPrice;

        // The line amount is what the customer sees and what the totals add up; it is rounded here,
        // once, so the sum of the printed lines always equals the printed total.
        Amount = unitPrice.Multiply(quantity).RoundToCents();

        var quantityNode = quantityTrace ?? CalculationNode.Input("Quantity", quantity, Unit);
        var priceNode = unitPriceTrace ?? CalculationNode.Input("Unit price", unitPrice.Amount, $"{unitPrice.Currency}/{Unit}");
        EnsureExplains(quantityNode, quantity, nameof(quantityTrace));
        EnsureExplains(priceNode, unitPrice.Amount, nameof(unitPriceTrace));
        Calculation = CalculationNode.Computed(
            Description, Amount.Amount, Amount.Currency,
            $"{quantityNode.Label} × {priceNode.Label}, rounded half away from zero to cents",
            quantityNode, priceNode);
    }

    /// <summary>
    /// How <see cref="Amount"/> was calculated, down to the prices, readings and days it started from.
    /// <c>null</c> only for lines saved before calculation trees existed.
    /// </summary>
    public CalculationNode? Calculation { get; private set; }

    /// <summary>
    /// The same line with the opposite quantity, for a credit note. The unit price keeps its sign, so the line
    /// still reads "quantity × price"; rounding half away from zero is symmetric, so the amount is exactly −<see cref="Amount"/>.
    /// </summary>
    internal InvoiceLine Reversed(string invoiceNumber)
    {
        // The reversed line keeps the whole derivation of the original quantity and price, so it can be explained too.
        var quantity = Calculation?.Inputs[0] ?? CalculationNode.Input("Quantity", Quantity, Unit);
        var reversed = CalculationNode.Computed(
            $"{quantity.Label}, reversed", -Quantity, Unit, $"−1 × quantity of line {Position} on invoice {invoiceNumber}", quantity);
        var line = new InvoiceLine(Position, Type, Description, -Quantity, Unit, UnitPrice, reversed, Calculation?.Inputs[1]);
        if (line.Amount != -Amount)
        {
            throw new InvalidOperationException($"Reversed line {Position} gives {line.Amount}, expected {-Amount}.");
        }

        return line;
    }

    // An explanation that does not end in the billed number would be worse than none.
    private static void EnsureExplains(CalculationNode trace, decimal value, string parameterName)
    {
        if (trace.Result != value)
        {
            throw new ArgumentException($"The calculation '{trace.Label}' gives {trace.Result}, but the line uses {value}.", parameterName);
        }
    }

    private InvoiceLine()
    {
    }

    /// <summary>Technical key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Line number on the invoice (Positionsnummer), starting at 1.</summary>
    public int Position { get; private set; }

    /// <summary>What the line charges for.</summary>
    public InvoiceLineType Type { get; private set; }

    /// <summary>Text printed on the invoice.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>Billed quantity, e.g. kWh or days.</summary>
    public decimal Quantity { get; private set; }

    /// <summary>Unit of <see cref="Quantity"/>, e.g. <c>kWh</c> or <c>days</c>.</summary>
    public string Unit { get; private set; } = string.Empty;

    /// <summary>Net price per unit, not rounded.</summary>
    public Money UnitPrice { get; private set; } = null!;

    /// <summary>Net line amount, rounded to cents.</summary>
    public Money Amount { get; private set; } = null!;
}
