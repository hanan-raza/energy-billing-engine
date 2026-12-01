using System.ComponentModel.DataAnnotations;

namespace EnergyBillingEngine.Api.Billing;

/// <summary>Bill one contract for a period of German calendar days.</summary>
/// <param name="ContractNumber">The contract (Vertragsnummer).</param>
/// <param name="From">First billed day (<c>yyyy-MM-dd</c>). Days before the contract starts are left out.</param>
/// <param name="To">Last billed day, inclusive (<c>yyyy-MM-dd</c>). Days after the contract ends are left out.</param>
/// <param name="StartReadingKwh">Meter reading at the start of <paramref name="From"/>. Give both readings for meter-reading billing.</param>
/// <param name="EndReadingKwh">Meter reading at the end of <paramref name="To"/>. Leave both readings out to bill the 15-minute values from meter-data-service.</param>
public sealed record CreateInvoiceRequest(
    [Required] string? ContractNumber,
    [Required] DateOnly? From,
    [Required] DateOnly? To,
    decimal? StartReadingKwh,
    decimal? EndReadingKwh);
