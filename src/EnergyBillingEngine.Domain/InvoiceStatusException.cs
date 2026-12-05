namespace EnergyBillingEngine.Domain;

/// <summary>The invoice is not in a status that allows the requested step, e.g. cancelling it a second time.</summary>
public sealed class InvoiceStatusException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public InvoiceStatusException()
    {
    }

    /// <summary>Creates the exception with a message for the caller.</summary>
    public InvoiceStatusException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public InvoiceStatusException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
