namespace EnergyBillingEngine.Domain;

/// <summary>A tariff change of a running contract (Preisanpassung, Tarifwechsel), effective from a calendar day.</summary>
public sealed class ContractTariffChange
{
    internal ContractTariffChange(DateOnly effectiveFrom, Tariff tariff)
    {
        ArgumentNullException.ThrowIfNull(tariff);
        EffectiveFrom = effectiveFrom;
        Tariff = tariff;
    }

    private ContractTariffChange()
    {
    }

    /// <summary>Technical key.</summary>
    public Guid Id { get; private set; }

    /// <summary>First day the new tariff applies.</summary>
    public DateOnly EffectiveFrom { get; private set; }

    /// <summary>Key of <see cref="Tariff"/>.</summary>
    public Guid TariffId { get; private set; }

    /// <summary>The tariff from <see cref="EffectiveFrom"/> on. Must be loaded explicitly from the database.</summary>
    public Tariff Tariff { get; private set; } = null!;
}
