using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Infrastructure.Persistence.Conversions;

/// <summary>
/// Stores a <see cref="CalculationNode"/> tree as JSON text in one column of its invoice line.
/// </summary>
/// <remarks>
/// A tree of unknown depth does not fit relational columns, it is always read with its line and never queried
/// by its parts, so one text column is enough. Plain text works on both providers, unlike native JSON types.
/// </remarks>
internal static class CalculationJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // Keeps "×", "÷" and umlauts readable in the column instead of \u escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(CalculationNode node) => JsonSerializer.Serialize(node, Options);

    public static CalculationNode Deserialize(string json) =>
        JsonSerializer.Deserialize<CalculationNode>(json, Options)
        ?? throw new JsonException("An invoice line calculation is stored as JSON null.");
}
