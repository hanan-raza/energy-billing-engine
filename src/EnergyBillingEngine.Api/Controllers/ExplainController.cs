using EnergyBillingEngine.Api.Billing;
using EnergyBillingEngine.Application.Billing;
using Microsoft.AspNetCore.Mvc;

namespace EnergyBillingEngine.Api.Controllers;

/// <summary>"Explain my bill": how every amount of an invoice was calculated.</summary>
[ApiController]
[Route("api/billing/invoices/{id:guid}/explain")]
public sealed class ExplainController(IBillingStore store) : ControllerBase
{
    /// <summary>Returns the calculation tree of an invoice.</summary>
    /// <remarks>
    /// The root is the gross total (net total + VAT). Below it every line is broken down into the prices, meter
    /// readings, days and quarter-hour sums it was calculated from. Each node has the same shape: <c>label</c>,
    /// <c>result</c>, <c>unit</c>, <c>formula</c> (left out for plain inputs) and <c>inputs</c>.
    /// The tree is the one stored when the invoice was created, so later price changes do not alter it.
    /// </remarks>
    /// <param name="id">Technical key of the invoice.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The calculation tree.</response>
    /// <response code="404">No invoice with this key.</response>
    /// <response code="409">The invoice was created before calculation trees were recorded.</response>
    [HttpGet]
    [ProducesResponseType<CalculationNodeView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var invoice = await store.FindInvoiceAsync(id, cancellationToken);
        if (invoice is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown invoice", detail: $"No invoice with key {id}.");
        }

        if (invoice.Lines.Any(l => l.Calculation is null) || !invoice.IsComplete)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "No calculation recorded",
                detail: $"Invoice {invoice.InvoiceNumber} was created before calculation trees were recorded.");
        }

        return Ok(CalculationNodeView.From(invoice.Explain()));
    }
}
