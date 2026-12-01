namespace EnergyBillingEngine.Infrastructure.Pdf;

/// <summary>The supplier printed as the issuer of every invoice (configuration section <c>InvoicePdf</c>).</summary>
/// <remarks>The defaults are synthetic placeholders; a real deployment sets its own company data.</remarks>
public sealed class InvoicePdfOptions
{
    /// <summary>Configuration section the options are read from.</summary>
    public const string Section = "InvoicePdf";

    /// <summary>Legal name of the supplier (Lieferant).</summary>
    public string IssuerName { get; set; } = "Example Energy Supply GmbH";

    /// <summary>Postal address, one entry per line.</summary>
    public IReadOnlyList<string> IssuerAddress { get; set; } = ["Musterstraße 1", "12345 Musterstadt"];
}
