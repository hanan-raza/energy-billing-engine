using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Tests.Integration.GoldenMaster;

/// <summary>
/// The invoice as canonical JSON: everything a customer pays and reads, nothing that differs from run to run.
/// </summary>
/// <remarks>
/// Left out or replaced: technical keys, and the invoice and contract numbers (they come from a sequence and from
/// unique test keys). Numbers are written without trailing zeros: SQL Server returns <c>31.00000</c> from a
/// <c>decimal(18,5)</c> column where the domain built <c>31</c>. They are the same value, and the snapshot is
/// shared by both databases, whatever scale each provider hands back.
/// </remarks>
internal static class InvoiceSnapshot
{
    public const string InvoiceNumberPlaceholder = "<invoice number>";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Of(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var json = new JsonObject
        {
            ["type"] = invoice.Type.ToString(),
            ["status"] = invoice.Status.ToString(),
            ["issuedOn"] = invoice.IssuedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["periodStart"] = invoice.Period.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["periodEnd"] = invoice.Period.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["currency"] = invoice.Currency,
            ["netTotal"] = Number(invoice.NetTotal.Amount),
            ["vatTotal"] = Number(invoice.VatTotal.Amount),
            ["grossTotal"] = Number(invoice.GrossTotal.Amount),
            ["lines"] = new JsonArray([.. invoice.Lines.Select(Line)]),
            ["explanation"] = Node(invoice.Explain(), invoice.InvoiceNumber),
        };
        return json.ToJsonString(Options);
    }

    private static JsonObject Line(InvoiceLine line) => new()
    {
        ["position"] = line.Position,
        ["type"] = line.Type.ToString(),
        ["description"] = line.Description,
        ["quantity"] = Number(line.Quantity),
        ["unit"] = line.Unit,
        ["unitPrice"] = Number(line.UnitPrice.Amount),
        ["amount"] = Number(line.Amount.Amount),
    };

    private static JsonObject Node(CalculationNode node, string invoiceNumber)
    {
        var json = new JsonObject
        {
            ["label"] = node.Label.Replace(invoiceNumber, InvoiceNumberPlaceholder, StringComparison.Ordinal),
            ["result"] = Number(node.Result),
            ["unit"] = node.Unit,
        };
        if (node.Formula is not null)
        {
            json["formula"] = node.Formula;
            json["inputs"] = new JsonArray([.. node.Inputs.Select(i => Node(i, invoiceNumber))]);
        }

        return json;
    }

    // Drops trailing zeros (31.00000 → 31, 0.300000 → 0.3) without losing a digit; never scientific notation.
    private static JsonValue Number(decimal value) =>
        JsonValue.Create(decimal.Parse(value.ToString("0.############################", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
}
