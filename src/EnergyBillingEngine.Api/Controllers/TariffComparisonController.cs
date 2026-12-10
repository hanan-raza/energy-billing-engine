using System.ComponentModel.DataAnnotations;
using EnergyBillingEngine.Api.Billing;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.AspNetCore.Mvc;

namespace EnergyBillingEngine.Api.Controllers;

/// <summary>Tariff comparison (Tarifvergleich): would a dynamic tariff have been cheaper for this customer?</summary>
[ApiController]
[Route("api/billing/customers/{id:guid}/tariff-comparison")]
public sealed class TariffComparisonController(BillingService billing) : ControllerBase
{
    /// <summary>Compares the customer's fixed tariffs with a dynamic tariff over a period, from the measured 15-minute values.</summary>
    /// <remarks>
    /// Both totals are priced like an invoice: base price, energy, levies and VAT, split at tariff changes. Only the
    /// tariff differs, so the saving is what the switch would have changed. Nothing is saved and no invoice number is used.
    /// </remarks>
    /// <param name="id">Technical key of the customer.</param>
    /// <param name="periodStart">First day (<c>yyyy-MM-dd</c>).</param>
    /// <param name="periodEnd">Last day, inclusive (<c>yyyy-MM-dd</c>).</param>
    /// <param name="dynamicTariffId">Technical key of the dynamic tariff to compare against.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The comparison, in total and per contract.</response>
    /// <response code="400">A missing parameter or a reversed period.</response>
    /// <response code="404">No customer with this key.</response>
    /// <response code="422">
    /// The tariff is unknown or not dynamic, no contract supplies in the period, a contract is dynamic already, or the
    /// 15-minute values or spot prices are incomplete.
    /// </response>
    [HttpGet]
    [ProducesResponseType<TariffComparisonView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Get(
        Guid id,
        [FromQuery, Required] DateOnly? periodStart,
        [FromQuery, Required] DateOnly? periodEnd,
        [FromQuery, Required] Guid? dynamicTariffId,
        CancellationToken cancellationToken)
    {
        if (periodStart > periodEnd)
        {
            ModelState.AddModelError(nameof(periodEnd), "The period ends before it starts.");
            return ValidationProblem(ModelState);
        }

        try
        {
            var comparison = await billing.CompareTariffsAsync(
                id, new BillingPeriod(periodStart!.Value, periodEnd!.Value), dynamicTariffId!.Value, cancellationToken);
            return comparison is null
                ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown customer", detail: $"No customer with key {id}.")
                : Ok(TariffComparisonView.From(comparison));
        }
        catch (BillingException ex)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "The tariffs cannot be compared", detail: ex.Message);
        }
    }
}
