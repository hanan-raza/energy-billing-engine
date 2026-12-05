using EnergyBillingEngine.Api.Billing;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.AspNetCore.Mvc;

namespace EnergyBillingEngine.Api.Controllers;

/// <summary>Creates and reads invoices (Rechnungen).</summary>
[ApiController]
[Route("api/billing/invoices")]
public sealed class InvoicesController(BillingService billing, IBillingStore store, IInvoicePdfRenderer pdf) : ControllerBase
{
    /// <summary>Bills a contract for a period and saves the invoice.</summary>
    /// <remarks>
    /// With both meter readings the consumption is end − start reading. Without readings the 15-minute values of
    /// the market location are fetched from meter-data-service and priced in their time-of-use bands.
    /// </remarks>
    /// <param name="request">Contract, period and, for meter-reading billing, the two readings.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="201">The invoice; <c>Location</c> points to it.</response>
    /// <response code="400">Missing fields, a reversed period, or only one reading.</response>
    /// <response code="422">The contract cannot be billed: unknown, not supplying in the period, already billed, or incomplete data.</response>
    [HttpPost]
    [ProducesResponseType<InvoiceView>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateInvoiceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.From > request.To)
        {
            ModelState.AddModelError(nameof(request.To), "The period ends before it starts.");
        }

        if (request.StartReadingKwh.HasValue != request.EndReadingKwh.HasValue)
        {
            ModelState.AddModelError(nameof(request.EndReadingKwh), "Give both meter readings, or neither for interval billing.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        ConsumptionBasis consumption = request.StartReadingKwh is { } start && request.EndReadingKwh is { } end
            ? new MeterReadings(start, end)
            : IntervalData.Instance;

        try
        {
            var invoice = await billing.BillAsync(
                new BillingRequest(request.ContractNumber!, new BillingPeriod(request.From!.Value, request.To!.Value), consumption),
                cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = invoice.Id }, InvoiceView.From(invoice));
        }
        catch (BillingException ex)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "The contract cannot be billed", detail: ex.Message);
        }
    }

    /// <summary>Returns an invoice with its lines.</summary>
    /// <param name="id">Technical key from the <c>Location</c> of the create response.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The invoice.</response>
    /// <response code="404">No invoice with this key.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<InvoiceView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        await store.FindInvoiceAsync(id, cancellationToken) is { } invoice
            ? Ok(InvoiceView.From(invoice))
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown invoice", detail: $"No invoice with key {id}.");

    /// <summary>Cancels an issued invoice (Storno) and returns the credit note that reverses it.</summary>
    /// <remarks>
    /// The invoice is not changed or deleted, only marked cancelled; the credit note carries every line with the
    /// opposite sign, so both together add up to zero. The billed period is then free for a corrected invoice.
    /// </remarks>
    /// <param name="id">Technical key of the invoice to cancel.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="201">The credit note; <c>Location</c> points to it.</response>
    /// <response code="404">No invoice with this key.</response>
    /// <response code="409">The invoice is already cancelled, still a draft, or itself a credit note.</response>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<InvoiceView>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return await billing.CancelAsync(id, cancellationToken) is { } creditNote
                ? CreatedAtAction(nameof(Get), new { id = creditNote.Id }, InvoiceView.From(creditNote))
                : Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown invoice", detail: $"No invoice with key {id}.");
        }
        catch (InvoiceStatusException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The invoice cannot be cancelled", detail: ex.Message);
        }
    }

    /// <summary>Returns the invoice as a printable PDF (A4).</summary>
    /// <remarks>
    /// Rendered on request from the stored invoice, so it always shows the saved amounts. GET rather than POST:
    /// rendering changes nothing and can be repeated, and a browser can open the link directly.
    /// </remarks>
    /// <param name="id">Technical key of the invoice.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The PDF, named after the invoice number.</response>
    /// <response code="404">No invoice with this key.</response>
    /// <response code="409">The invoice has no VAT line yet (only invoices created before VAT lines existed).</response>
    [HttpGet("{id:guid}/pdf")]
    [Produces("application/pdf", "application/problem+json")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "application/pdf")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken cancellationToken)
    {
        var invoice = await store.FindInvoiceAsync(id, cancellationToken);
        var customer = invoice is null ? null : await store.FindCustomerAsync(invoice.Contract.CustomerId, cancellationToken);
        if (invoice is null || customer is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown invoice", detail: $"No invoice with key {id}.");
        }

        if (!invoice.IsComplete)
        {
            // Without the VAT line the invoice is not final; printing it would produce a document without an amount due.
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Invoice not complete",
                detail: $"Invoice {invoice.InvoiceNumber} has no VAT line and cannot be printed.");
        }

        return File(pdf.Render(invoice, customer), "application/pdf", $"{invoice.InvoiceNumber}.pdf");
    }
}
