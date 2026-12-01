using EnergyBillingEngine.Domain;

namespace EnergyBillingEngine.Application.Billing;

/// <summary>Turns an invoice into the printable document sent to the customer.</summary>
public interface IInvoicePdfRenderer
{
    /// <summary>Renders a complete invoice (VAT applied) as a PDF document.</summary>
    /// <param name="invoice">The invoice with its lines and contract.</param>
    /// <param name="customer">The billed customer, printed as the recipient.</param>
    /// <exception cref="InvalidOperationException">The invoice has no VAT line yet.</exception>
    byte[] Render(Invoice invoice, Customer customer);
}
