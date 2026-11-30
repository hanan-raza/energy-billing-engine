namespace EnergyBillingEngine.Application.Billing;

/// <summary>
/// A contract cannot be billed as requested: unknown contract, already billed, incomplete meter data and the like.
/// The message says what is wrong in business terms; nothing was saved.
/// </summary>
public sealed class BillingException : Exception
{
    /// <summary>Creates an exception without a message.</summary>
    public BillingException()
    {
    }

    /// <summary>Creates an exception with a business explanation.</summary>
    public BillingException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an exception with a business explanation and its cause.</summary>
    public BillingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
