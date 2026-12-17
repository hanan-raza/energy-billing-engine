namespace EnergyBillingEngine.Domain;

/// <summary>Supply contract (Liefervertrag) for one market location, under a tariff that may change over time.</summary>
public sealed class Contract
{
    /// <summary>Maximum length of <see cref="ContractNumber"/>.</summary>
    public const int ContractNumberMaxLength = 20;

    private readonly List<ContractTariffChange> _tariffChanges = [];

    internal Contract(string contractNumber, string marketLocationId, Tariff tariff, DateOnly startDate, VatRate vatRate)
    {
        ArgumentNullException.ThrowIfNull(tariff);
        ArgumentNullException.ThrowIfNull(vatRate);
        if (!Domain.MarketLocationId.IsValid(marketLocationId))
        {
            throw new ArgumentException($"'{marketLocationId}' is not a valid market location ID (MaLo-ID).", nameof(marketLocationId));
        }

        ContractNumber = Text.Required(contractNumber, ContractNumberMaxLength, nameof(contractNumber));
        MarketLocationId = marketLocationId;
        Tariff = tariff;
        StartDate = startDate;
        VatRate = vatRate;
    }

    private Contract()
    {
    }

    /// <summary>Technical key, assigned when the contract is added to the database context.</summary>
    public Guid Id { get; private set; }

    /// <summary>The customer who signed the contract.</summary>
    public Guid CustomerId { get; private set; }

    /// <summary>Contract number (Vertragsnummer).</summary>
    public string ContractNumber { get; private set; } = string.Empty;

    /// <summary>The supplied market location (Marktlokation, MaLo-ID).</summary>
    public string MarketLocationId { get; private set; } = string.Empty;

    /// <summary>Key of <see cref="Tariff"/>.</summary>
    public Guid TariffId { get; private set; }

    /// <summary>The tariff agreed at signing. Must be loaded explicitly when the contract comes from the database.</summary>
    /// <remarks>Later tariffs are in <see cref="TariffChanges"/>; <see cref="TariffHistory"/> combines both.</remarks>
    public Tariff Tariff { get; private set; } = null!;

    /// <summary>First day of supply (Lieferbeginn).</summary>
    public DateOnly StartDate { get; private set; }

    /// <summary>VAT rate of the invoices under this contract, e.g. 19 % standard or 7 % reduced.</summary>
    public VatRate VatRate { get; private set; } = VatRate.Standard;

    /// <summary>Last day of supply (Lieferende), or <c>null</c> while the contract runs open-ended.</summary>
    public DateOnly? EndDate { get; private set; }

    /// <summary>True if the market location is supplied under this contract on <paramref name="day"/>.</summary>
    public bool IsActiveOn(DateOnly day) => day >= StartDate && (EndDate is null || day <= EndDate);

    /// <summary>True if the contract supplies on at least one day of <paramref name="period"/>.</summary>
    public bool Overlaps(BillingPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return StartDate <= period.End && (EndDate is null || EndDate >= period.Start);
    }

    /// <summary>Ends supply after <paramref name="lastDay"/> (Kündigung, Auszug, Lieferantenwechsel).</summary>
    /// <exception cref="ArgumentException"><paramref name="lastDay"/> is before the start of supply.</exception>
    /// <exception cref="InvalidOperationException">The contract has already ended, or a tariff change takes effect after <paramref name="lastDay"/>.</exception>
    public void Terminate(DateOnly lastDay)
    {
        if (EndDate is not null)
        {
            throw new InvalidOperationException($"Contract {ContractNumber} already ended on {EndDate:yyyy-MM-dd}.");
        }

        if (lastDay < StartDate)
        {
            throw new ArgumentException($"Supply cannot end ({lastDay:yyyy-MM-dd}) before it starts ({StartDate:yyyy-MM-dd}).", nameof(lastDay));
        }

        if (_tariffChanges.FirstOrDefault(c => c.EffectiveFrom > lastDay) is { } later)
        {
            throw new InvalidOperationException($"Contract {ContractNumber} has a tariff change on {later.EffectiveFrom:yyyy-MM-dd}, after {lastDay:yyyy-MM-dd}.");
        }

        EndDate = lastDay;
    }

    /// <summary>Tariff changes after signing, in the order they were agreed.</summary>
    public IReadOnlyList<ContractTariffChange> TariffChanges => _tariffChanges;

    /// <summary>
    /// The full tariff history, starting with the signed tariff on <see cref="StartDate"/>; the input of
    /// <see cref="PeriodSplitter"/>. All tariffs must be loaded when the contract comes from the database.
    /// </summary>
    public IReadOnlyList<TariffChange> TariffHistory =>
    [
        new TariffChange(StartDate, Tariff),
        .. _tariffChanges.OrderBy(c => c.EffectiveFrom).Select(c => new TariffChange(c.EffectiveFrom, c.Tariff)),
    ];

    /// <summary>
    /// The tariff in effect on <paramref name="day"/>: the latest change on or before that day. Before the start of
    /// supply it is the signed tariff, after the end the last one that applied.
    /// </summary>
    public Tariff TariffOn(DateOnly day) => TariffHistory.LastOrDefault(c => c.EffectiveFrom <= day)?.Tariff ?? Tariff;

    /// <summary>Supplies under <paramref name="tariff"/> from <paramref name="effectiveFrom"/> on (Preisanpassung, Tarifwechsel).</summary>
    /// <exception cref="ArgumentException">The day is not after the start of supply, lies after its end, or already has a change.</exception>
    public ContractTariffChange ChangeTariff(DateOnly effectiveFrom, Tariff tariff)
    {
        ArgumentNullException.ThrowIfNull(tariff);
        if (effectiveFrom <= StartDate)
        {
            throw new ArgumentException($"A tariff change must take effect after the start of supply ({StartDate:yyyy-MM-dd}).", nameof(effectiveFrom));
        }

        if (EndDate is not null && effectiveFrom > EndDate)
        {
            throw new ArgumentException($"Contract {ContractNumber} ends on {EndDate:yyyy-MM-dd}.", nameof(effectiveFrom));
        }

        if (_tariffChanges.Any(c => c.EffectiveFrom == effectiveFrom))
        {
            // Two tariffs on one day would make the price depend on the order of the changes.
            throw new ArgumentException($"Contract {ContractNumber} already changes tariff on {effectiveFrom:yyyy-MM-dd}.", nameof(effectiveFrom));
        }

        var change = new ContractTariffChange(effectiveFrom, tariff);
        _tariffChanges.Add(change);
        return change;
    }

    /// <summary>
    /// The days of <paramref name="period"/> on which this contract supplies, or <c>null</c> if there are none.
    /// A contract that starts on the 10th is billed from the 10th, not from the first of the month.
    /// </summary>
    public BillingPeriod? SuppliedDaysOf(BillingPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return period.Intersect(new BillingPeriod(StartDate, EndDate ?? DateOnly.MaxValue));
    }
}
