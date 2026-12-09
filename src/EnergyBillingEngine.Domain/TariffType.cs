namespace EnergyBillingEngine.Domain;

/// <summary>How a tariff prices energy (Tarifart).</summary>
public enum TariffType
{
    /// <summary>A fixed energy price per kWh, optionally with time-of-use bands (Festpreistarif).</summary>
    Fixed,

    /// <summary>
    /// A dynamic tariff (dynamischer Stromtarif, §41a EnWG): the day-ahead spot price of each hour plus a fixed
    /// markup per kWh. Needs 15-minute consumption, because a total for the period says nothing about when energy was used.
    /// </summary>
    Dynamic,
}
