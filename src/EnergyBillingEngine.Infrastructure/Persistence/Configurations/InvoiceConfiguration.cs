using EnergyBillingEngine.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnergyBillingEngine.Infrastructure.Persistence.Configurations;

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("Invoices");
        builder.HasKey(i => i.Id);

        builder.Property(i => i.InvoiceNumber).HasMaxLength(Invoice.InvoiceNumberMaxLength).IsUnicode(false);
        builder.HasIndex(i => i.InvoiceNumber).IsUnique();

        builder.Property(i => i.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);

        builder.Property(i => i.Type).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);

        // One-to-one: the unique index on CancelledInvoiceId lets the database refuse a second credit note for the
        // same invoice, even when two cancellations run at the same time.
        builder.HasOne(i => i.CancelledInvoice)
            .WithOne()
            .HasForeignKey<Invoice>(i => i.CancelledInvoiceId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.ComplexProperty(i => i.Period, period =>
        {
            period.Property(p => p.Start).HasColumnName("PeriodStart");
            period.Property(p => p.End).HasColumnName("PeriodEnd");
        });

        builder.Ignore(i => i.NetTotal);
        builder.Ignore(i => i.VatTotal);
        builder.Ignore(i => i.GrossTotal);
        builder.Ignore(i => i.IsComplete);

        builder.HasOne(i => i.Contract)
            .WithMany()
            .HasForeignKey(i => i.ContractId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(i => i.Lines)
            .WithOne()
            .HasForeignKey("InvoiceId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
    }
}
