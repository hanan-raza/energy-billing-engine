namespace EnergyBillingEngine.Domain;

/// <summary>What kind of document an invoice is (Belegart).</summary>
public enum InvoiceType
{
    /// <summary>A normal invoice (Rechnung) that charges the customer.</summary>
    Invoice,

    /// <summary>
    /// A cancellation invoice (Stornorechnung, often called Gutschrift): the same lines with the opposite sign,
    /// so it and the cancelled invoice add up to zero.
    /// </summary>
    CreditNote,
}
