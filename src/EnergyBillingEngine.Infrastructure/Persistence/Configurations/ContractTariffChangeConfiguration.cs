using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnergyBillingEngine.Infrastructure.Persistence.Configurations;

internal sealed class ContractTariffChangeConfiguration : IEntityTypeConfiguration<ContractTariffChange>
{
    public void Configure(EntityTypeBuilder<ContractTariffChange> builder)
    {
        builder.ToTable("ContractTariffChanges");
        builder.HasKey(c => c.Id);

        // One tariff per contract and day; also the lookup order of the tariff history.
        builder.HasIndex("ContractId", nameof(ContractTariffChange.EffectiveFrom)).IsUnique();

        // A tariff used by a contract's history cannot be deleted.
        builder.HasOne(c => c.Tariff)
            .WithMany()
            .HasForeignKey(c => c.TariffId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
