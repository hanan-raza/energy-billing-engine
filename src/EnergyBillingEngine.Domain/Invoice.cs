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

    /// <summary>Normal invoice or credit note.</summary>
    public InvoiceType Type { get; private set; } = InvoiceType.Invoice;

    /// <summary>Life-cycle status; a new invoice is a draft until <see cref="Issue"/>.</summary>
    public InvoiceStatus Status { get; private set; } = InvoiceStatus.Draft;

    /// <summary>German calendar day the invoice was issued (Rechnungsdatum); <c>null</c> while a draft.</summary>
    /// <remarks>Also <c>null</c> for invoices issued before the date was recorded.</remarks>
    public DateOnly? IssuedOn { get; private set; }

    /// <summary>Key of <see cref="CancelledInvoice"/>; set only on a credit note.</summary>
    public Guid? CancelledInvoiceId { get; private set; }

    /// <summary>The invoice a credit note cancels; <c>null</c> for a normal invoice. Must be loaded explicitly.</summary>
    public Invoice? CancelledInvoice { get; private set; }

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
    /// <param name="type">What the line charges for.</param>
    /// <param name="description">Text printed on the invoice; also the label of the line's calculation.</param>
    /// <param name="quantity">Billed quantity.</param>
    /// <param name="unit">Unit of the quantity.</param>
    /// <param name="unitPrice">Net price per unit.</param>
    /// <param name="quantityTrace">How the quantity was derived; must result in <paramref name="quantity"/>. A plain input if omitted.</param>
    /// <param name="unitPriceTrace">How the unit price was derived; must result in its amount. A plain input if omitted.</param>
    /// <exception cref="ArgumentException">The line is a VAT line, the price is in another currency, a trace does not match, or a value is invalid.</exception>
    /// <exception cref="InvalidOperationException">VAT has already been applied.</exception>
    public InvoiceLine AddLine(
        InvoiceLineType type, string description, decimal quantity, string unit, Money unitPrice,
        CalculationNode? quantityTrace = null, CalculationNode? unitPriceTrace = null)
    {
        if (type == InvoiceLineType.Vat)
        {
            throw new ArgumentException("VAT is added with ApplyVat, which computes it from the net total.", nameof(type));
        }

        return Add(type, description, quantity, unit, unitPrice, quantityTrace, unitPriceTrace);
    }

    /// <summary>
    /// The calculation tree of the whole invoice: gross total = net total + VAT, the net total from every net line,
    /// each line down to the prices, readings and days it started from.
    /// </summary>
    /// <exception cref="InvalidOperationException">The invoice has no VAT yet, or a line was saved before calculation trees existed.</exception>
    public CalculationNode Explain()
    {
        if (!IsComplete)
        {
            throw new InvalidOperationException($"Invoice {InvoiceNumber} has no VAT line yet; only a complete invoice can be explained.");
        }

        if (_lines.Any(l => l.Calculation is null))
        {
            throw new InvalidOperationException($"Invoice {InvoiceNumber} was created before calculation trees were recorded.");
        }

        var lines = Lines;
        var net = CalculationNode.Computed(
            "Net total", NetTotal.Amount, Currency, "Sum of the net line amounts",
            [.. lines.Where(l => l.Type != InvoiceLineType.Vat).Select(l => l.Calculation!)]);
        var vat = lines.Single(l => l.Type == InvoiceLineType.Vat).Calculation!;
        return CalculationNode.Computed($"Invoice {InvoiceNumber}, gross total", GrossTotal.Amount, Currency, "Net total + VAT", net, vat);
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

        // The net line amounts are referenced by position, not copied with their whole trees; Explain shows those.
        var netTrace = CalculationNode.Computed(
            "Net total", vat.Net.Amount, Currency, "Sum of the net line amounts",
            [.. Lines.Select(l => CalculationNode.Input($"Line {l.Position}: {l.Description}", l.Amount.Amount, Currency))]);
        var rateTrace = CalculationNode.Computed(
            $"VAT rate {rate}", rate.Percent / 100m, "factor", "VAT rate in percent ÷ 100",
            CalculationNode.Input("VAT rate in percent", rate.Percent, "%"));
        var line = Add(InvoiceLineType.Vat, $"VAT {rate}", vat.Net.Amount, Currency, new Money(rate.Percent / 100m, Currency), netTrace, rateTrace);

        // Same multiplication and rounding as VatEngine; checked so the two can never drift apart.
        if (line.Amount != vat.Vat)
        {
            throw new InvalidOperationException($"VAT line {line.Amount} differs from the computed VAT {vat.Vat}.");
        }

        return line;
    }

    /// <summary>Makes the complete invoice final: from now on it can only be cancelled, never changed.</summary>
    /// <param name="issuedOn">Invoice date (Rechnungsdatum), a German calendar day.</param>
    /// <exception cref="InvoiceStatusException">The invoice is not a draft, or has no VAT line yet.</exception>
    public void Issue(DateOnly issuedOn)
    {
        if (Status != InvoiceStatus.Draft)
        {
            throw new InvoiceStatusException($"Invoice {InvoiceNumber} is {Status.ToString().ToLowerInvariant()}; only a draft can be issued.");
        }

        if (!IsComplete)
        {
            throw new InvoiceStatusException($"Invoice {InvoiceNumber} has no VAT line yet; only a complete invoice can be issued.");
        }

        Status = InvoiceStatus.Issued;
        IssuedOn = issuedOn;
    }

    /// <summary>Throws unless <see cref="Cancel"/> would accept the invoice: a normal invoice that is issued.</summary>
    /// <exception cref="InvoiceStatusException">The invoice is a credit note, a draft, or already cancelled.</exception>
    public void EnsureCancellable()
    {
        if (Type == InvoiceType.CreditNote)
        {
            throw new InvoiceStatusException($"{InvoiceNumber} is a credit note; a credit note cannot be cancelled.");
        }

        if (Status != InvoiceStatus.Issued)
        {
            throw new InvoiceStatusException(Status == InvoiceStatus.Cancelled
                ? $"Invoice {InvoiceNumber} is already cancelled."
                : $"Invoice {InvoiceNumber} is a draft; only an issued invoice can be cancelled.");
        }
    }

    /// <summary>
    /// Cancels the issued invoice (Storno): returns an issued credit note with every line reversed, and marks this
    /// invoice <see cref="InvoiceStatus.Cancelled"/>.
    /// </summary>
    /// <remarks>
    /// An issued invoice is never edited or deleted: the customer and the tax office have it. The credit note
    /// reverses it with a document of its own, so both stay in the books and add up to zero. A corrected invoice
    /// can then be billed for the same period.
    /// </remarks>
    /// <param name="creditNoteNumber">Number of the credit note, from the same number range as invoices.</param>
    /// <param name="issuedOn">Date of the credit note; not before the invoice date.</param>
    /// <exception cref="InvoiceStatusException">The invoice is a credit note, a draft, or already cancelled.</exception>
    /// <exception cref="ArgumentException">The credit note would be dated before the invoice, or the number is invalid.</exception>
    public Invoice Cancel(string creditNoteNumber, DateOnly issuedOn)
    {
        EnsureCancellable();
        if (issuedOn < IssuedOn)
        {
            throw new ArgumentException($"A credit note cannot be dated before its invoice ({IssuedOn:yyyy-MM-dd}).", nameof(issuedOn));
        }

        var creditNote = new Invoice(creditNoteNumber, Contract, Period, Currency)
        {
            Type = InvoiceType.CreditNote,
            CancelledInvoice = this,
            CancelledInvoiceId = Id,
        };
        creditNote._lines.AddRange(Lines.Select(l => l.Reversed(InvoiceNumber)));

        // Each line is checked on its own; the totals as well, because they are what the books net against each other.
        if (creditNote.NetTotal != -NetTotal || creditNote.VatTotal != -VatTotal)
        {
            throw new InvalidOperationException($"Credit note {creditNoteNumber} does not reverse invoice {InvoiceNumber} exactly.");
        }

        creditNote.Status = InvoiceStatus.Issued;
        creditNote.IssuedOn = issuedOn;
        Status = InvoiceStatus.Cancelled;
        return creditNote;
    }

    private InvoiceLine Add(
        InvoiceLineType type, string description, decimal quantity, string unit, Money unitPrice,
        CalculationNode? quantityTrace, CalculationNode? unitPriceTrace)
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

        var line = new InvoiceLine(_lines.Count + 1, type, description, quantity, unit, unitPrice, quantityTrace, unitPriceTrace);
        _lines.Add(line);
        return line;
    }
}
