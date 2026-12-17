using EnergyBillingEngine.Api.Billing;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using Microsoft.AspNetCore.Mvc;

namespace EnergyBillingEngine.Api.Controllers;

/// <summary>Read access to customers (Endkunden) and their supply contracts (Lieferverträge).</summary>
[ApiController]
[Route("api/billing/customers")]
public sealed class CustomersController(IBillingStore store, TimeProvider time) : ControllerBase
{
    /// <summary>All customers with their market locations and contract counts, ordered by name.</summary>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The customers; "active" means supplied today, as a German calendar day.</response>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<CustomerSummaryView>>(StatusCodes.Status200OK)]
    public async Task<IReadOnlyList<CustomerSummaryView>> List(CancellationToken cancellationToken)
    {
        var today = Today();
        var customers = await store.GetCustomersAsync(cancellationToken);
        return [.. customers.Select(c => CustomerSummaryView.From(c, today))];
    }

    /// <summary>One customer.</summary>
    /// <param name="id">Technical key of the customer.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The customer.</response>
    /// <response code="404">No customer with this key.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<CustomerView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var customer = await store.FindCustomerAsync(id, cancellationToken);
        return customer is null ? UnknownCustomer(id) : Ok(CustomerView.From(customer));
    }

    /// <summary>The customer's contracts, including ended ones, each with the tariff in effect today.</summary>
    /// <param name="id">Technical key of the customer.</param>
    /// <param name="cancellationToken">Aborts the request.</param>
    /// <response code="200">The contracts, ordered by start of supply.</response>
    /// <response code="404">No customer with this key.</response>
    [HttpGet("{id:guid}/contracts")]
    [ProducesResponseType<IReadOnlyList<ContractView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Contracts(Guid id, CancellationToken cancellationToken)
    {
        // A customer without contracts is an empty list, an unknown one is 404: the two must not look the same.
        if (await store.FindCustomerAsync(id, cancellationToken) is null)
        {
            return UnknownCustomer(id);
        }

        var today = Today();
        var contracts = await store.GetContractsAsync(id, cancellationToken);
        return Ok(contracts.Select(c => ContractView.From(c, today)).ToList());
    }

    // Contracts run in German calendar days: shortly after midnight in Berlin it is already the next day, while UTC is not.
    private DateOnly Today() => GermanCalendar.DayOf(time.GetUtcNow());

    private ObjectResult UnknownCustomer(Guid id) =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown customer", detail: $"No customer with key {id}.");
}
