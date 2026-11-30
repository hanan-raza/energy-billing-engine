namespace EnergyBillingEngine.Domain;

/// <summary>Invoice (Rechnung) for one contract and billing period.</summary>
/// <remarks>
/// Net lines come first; <see cref="ApplyVat"/> adds the VAT line last and completes the invoice, so the VAT
/// always matches the net total it was computed on.
/// </remarks>
public sealed class Invoice
{
    /// <summary>Maximum length of <see cref="InvoiceNumber"/>.</summary>
    public const int InvoiceNumberMaxLength = 20;

    private readonly List<InvoiceLine> _lines = [];

    /// <summary>Creates an invoice without lines.</summary>
    /// <param name="invoiceNumber">Business key printed on the invoice (Rechnungsnummer).</param>
    /// <param name="contract">The billed contract.</param>
    /// <param name="period">The billed days; must overlap the contract's supply.</param>
    /// <param name="currency">Currency of every line.</param>
    /// <exception cref="ArgumentException">The period lies outside the contract, or a value is invalid.</exception>
    public Invoice(string invoiceNumber, Contract contract, BillingPeriod period, string currency = Money.Euro)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(period);
        if (!contract.Overlaps(period))
        {
            throw new ArgumentException(
                $"Contract {contract.ContractNumber} does not supply between {period.Start:yyyy-MM-dd} and {period.End:yyyy-MM-dd}.",
                nameof(period));
        }

        if (!Money.IsCurrencyCode(currency))
        {
            throw new ArgumentException($"'{currency}' is not a three-letter ISO 4217 currency code.", nameof(currency));
        }

        InvoiceNumber = Text.Required(invoiceNumber, InvoiceNumberMaxLength, nameof(invoiceNumber));
        Contract = contract;
        Period = period;
        Currency = currency;
    }

    private Invoice()
    {
    }

    /// <summary>Technical key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Invoice number (Rechnungsnummer).</summary>
    public string InvoiceNumber { get; private set; } = string.Empty;

    /// <summary>Key of <see cref="Contract"/>.</summary>
    public Guid ContractId { get; private set; }

    /// <summary>The billed contract. Must be loaded explicitly when the invoice comes from the database.</summary>
    public Contract Contract { get; private set; } = null!;

    /// <summary>The billed days.</summary>
    public BillingPeriod Period { get; private set; } = null!;

    /// <summary>Currency of every line.</summary>
    public string Currency { get; private set; } = Money.Euro;

    /// <summary>Lines in the order they were added.</summary>
    /// <remarks>Sorted by <see cref="InvoiceLine.Position"/>, because a database returns rows in no guaranteed order.</remarks>
    public IReadOnlyList<InvoiceLine> Lines => [.. _lines.OrderBy(l => l.Position)];

    /// <summary>Sum of the (already rounded) net line amounts, without VAT.</summary>
    public Money NetTotal => Money.Sum(_lines.Where(l => l.Type != InvoiceLineType.Vat).Select(l => l.Amount), Currency);

    /// <summary>The VAT amount; zero until <see cref="ApplyVat"/> was called.</summary>
    public Money VatTotal => Money.Sum(_lines.Where(l => l.Type == InvoiceLineType.Vat).Select(l => l.Amount), Currency);

    /// <summary>Amount the customer pays (Rechnungsbetrag brutto).</summary>
    public Money GrossTotal => NetTotal + VatTotal;

    /// <summary>True once the VAT line is added; the invoice then takes no further lines.</summary>
    public bool IsComplete => _lines.Any(l => l.Type == InvoiceLineType.Vat);

    /// <summary>Adds a net line; its amount is <paramref name="quantity"/> × <paramref name="unitPrice"/>, rounded to cents.</summary>
    /// <exception cref="ArgumentException">The line is a VAT line, the price is in another currency, or a value is invalid.</exception>
    /// <exception cref="InvalidOperationException">VAT has already been applied.</exception>
    public InvoiceLine AddLine(InvoiceLineType type, string description, decimal quantity, string unit, Money unitPrice)
    {
        if (type == InvoiceLineType.Vat)
        {
            throw new ArgumentException("VAT is added with ApplyVat, which computes it from the net total.", nameof(type));
        }

        return Add(type, description, quantity, unit, unitPrice);
    }

    /// <summary>
    /// Adds the VAT line, computed once on <see cref="NetTotal"/> by <see cref="VatEngine"/>, and completes the invoice.
    /// </summary>
    /// <remarks>The line reads "net total × rate": quantity is the net amount, unit price the rate as a fraction.</remarks>
    /// <exception cref="InvalidOperationException">VAT has already been applied.</exception>
    public InvoiceLine ApplyVat(VatRate rate)
    {
        ArgumentNullException.ThrowIfNull(rate);
        var vat = VatEngine.Calculate(_lines.Select(l => l.Amount), rate, Currency);
        var line = Add(InvoiceLineType.Vat, $"VAT {rate}", vat.Net.Amount, Currency, new Money(rate.Percent / 100m, Currency));

        // Same multiplication and rounding as VatEngine; checked so the two can never drift apart.
        if (line.Amount != vat.Vat)
        {
            throw new InvalidOperationException($"VAT line {line.Amount} differs from the computed VAT {vat.Vat}.");
        }

        return line;
    }

    private InvoiceLine Add(InvoiceLineType type, string description, decimal quantity, string unit, Money unitPrice)
    {
        ArgumentNullException.ThrowIfNull(unitPrice);
        if (IsComplete)
        {
            throw new InvalidOperationException($"Invoice {InvoiceNumber} already has its VAT line; add net lines before applying VAT.");
        }

        if (unitPrice.Currency != Currency)
        {
            throw new ArgumentException($"The invoice is in {Currency}, the price in {unitPrice.Currency}.", nameof(unitPrice));
        }

        var line = new InvoiceLine(_lines.Count + 1, type, description, quantity, unit, unitPrice);
        _lines.Add(line);
        return line;
    }
}
