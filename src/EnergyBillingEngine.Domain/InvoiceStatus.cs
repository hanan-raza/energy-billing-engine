namespace EnergyBillingEngine.Domain;

/// <summary>Where an invoice is in its life cycle (Rechnungsstatus).</summary>
public enum InvoiceStatus
{
    /// <summary>Being built (Entwurf): lines may still be added; not sent to the customer.</summary>
    Draft,

    /// <summary>Final and sent (gestellt): the amounts never change again; a correction needs a cancellation.</summary>
    Issued,

    /// <summary>Cancelled (storniert) by a credit note that reverses every line.</summary>
    Cancelled,
}
