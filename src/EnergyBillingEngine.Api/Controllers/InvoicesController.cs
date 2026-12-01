using EnergyBillingEngine.Api.Billing;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.AspNetCore.Mvc;

namespace EnergyBillingEngine.Api.Controllers;

/// <summary>Creates and reads invoices (Rechnungen).</summary>
[ApiController]
[Route("api/billing/invoices")]
public sealed class InvoicesController(BillingService billing, IBillingStore store) : ControllerBase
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
}
