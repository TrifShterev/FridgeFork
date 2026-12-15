using FridgeFork.Domain.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

// Billing rows have NO foreign key to users on purpose (like AuditLog): they survive an account erase.

internal static class BillingColumns
{
    public static PropertyBuilder<T> Name<T>(this PropertyBuilder<T> p) => p.HasConversion<string>().HasMaxLength(24).IsUnicode(false);

    public static PropertyBuilder<decimal> Money(this PropertyBuilder<decimal> p) => p.HasPrecision(19, 4);

    public static PropertyBuilder<string?> Ref(this PropertyBuilder<string?> p, int max = 128) =>
        p.HasMaxLength(max).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation);
}

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("Subscriptions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Provider).Name();
        builder.Property(s => s.RenewalMode).Name();
        builder.Property(s => s.PaymentMethodType).Name();
        builder.Property(s => s.Tier).Name();
        builder.Property(s => s.Period).Name();
        builder.Property(s => s.Status).Name();
        builder.Property(s => s.ProviderCustomerId).Ref();
        builder.Property(s => s.ProviderSubscriptionId).Ref();
        builder.Property(s => s.ProviderCheckoutId).Ref();
        builder.Property(s => s.PaymentFailedInvoiceId).Ref();
        builder.Property(s => s.Region).Name().HasDefaultValue(PriceRegion.Europe);
        builder.Property(s => s.Quantity).HasDefaultValue(1);

        // OrganizationId has no foreign key on purpose (billing outlives the organization; no cascade delete).
        builder.HasIndex(s => s.OrganizationId).HasFilter("[OrganizationId] IS NOT NULL");
        builder.HasIndex(s => s.UserId);
        builder.HasIndex(s => s.ProviderSubscriptionId).IsUnique().HasFilter("[ProviderSubscriptionId] IS NOT NULL");
        builder.HasIndex(s => new { s.Provider, s.ProviderCheckoutId }).IsUnique().HasFilter("[ProviderCheckoutId] IS NOT NULL");
    }
}

internal sealed class SubscriptionPaymentConfiguration : IEntityTypeConfiguration<SubscriptionPayment>
{
    public void Configure(EntityTypeBuilder<SubscriptionPayment> builder)
    {
        builder.ToTable("SubscriptionPayments");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.ProviderInvoiceId).Ref();
        builder.Property(p => p.ProviderPaymentRef).Ref();
        builder.Property(p => p.AmountNet).Money();
        builder.Property(p => p.Vat).Money();
        builder.Property(p => p.AmountGross).Money();
        builder.Property(p => p.RefundedAmount).Money();
        builder.Property(p => p.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();

        builder.HasIndex(p => p.SubscriptionId);
        builder.HasIndex(p => p.ProviderInvoiceId).IsUnique().HasFilter("[ProviderInvoiceId] IS NOT NULL");
        builder.HasOne<Subscription>().WithMany().HasForeignKey(p => p.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ImmediateStartConsentConfiguration : IEntityTypeConfiguration<ImmediateStartConsent>
{
    public void Configure(EntityTypeBuilder<ImmediateStartConsent> builder)
    {
        builder.ToTable("ImmediateStartConsents");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.CheckoutId).Ref();
        builder.Property(c => c.WordingVersion).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(c => c.WordingTextHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(c => c.Tier).Name();
        builder.Property(c => c.Period).Name();
        builder.Property(c => c.QuotedGross).Money();
        builder.Property(c => c.Currency).HasMaxLength(3).IsUnicode(false).IsRequired();
        builder.Property(c => c.Ip).HasMaxLength(45).IsUnicode(false);
        builder.Property(c => c.UserAgent).HasMaxLength(512);

        builder.HasIndex(c => c.UserId);
        builder.HasIndex(c => c.CheckoutId);
        builder.HasIndex(c => c.SubscriptionId);
        builder.HasOne<Subscription>().WithMany().HasForeignKey(c => c.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class WithdrawalRequestConfiguration : IEntityTypeConfiguration<WithdrawalRequest>
{
    public void Configure(EntityTypeBuilder<WithdrawalRequest> builder)
    {
        builder.ToTable("WithdrawalRequests");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Channel).Name();
        builder.Property(w => w.Status).Name();
        builder.Property(w => w.Name).HasMaxLength(200);
        builder.Property(w => w.Email).HasMaxLength(256);
        builder.Property(w => w.ContractRef).HasMaxLength(64).IsUnicode(false);
        builder.Property(w => w.CompensationAmount).HasPrecision(19, 4);
        builder.Property(w => w.RefundAmount).HasPrecision(19, 4);
        builder.Property(w => w.CalculationJson).HasMaxLength(4000);

        builder.HasIndex(w => w.SubscriptionId);
        builder.HasIndex(w => w.UserId);
        builder.HasIndex(w => new { w.Status, w.ReceivedAt });
        builder.HasOne<Subscription>().WithMany().HasForeignKey(w => w.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    public void Configure(EntityTypeBuilder<Refund> builder)
    {
        builder.ToTable("Refunds");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Kind).Name();
        builder.Property(r => r.Status).Name();
        builder.Property(r => r.Amount).Money();
        builder.Property(r => r.Reason).HasMaxLength(500);
        builder.Property(r => r.ProviderRefundId).Ref();

        builder.HasIndex(r => r.PaymentId);
        builder.HasIndex(r => r.ProviderRefundId).IsUnique().HasFilter("[ProviderRefundId] IS NOT NULL");
        builder.HasOne<SubscriptionPayment>().WithMany().HasForeignKey(r => r.PaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RenewalReminderClaimConfiguration : IEntityTypeConfiguration<RenewalReminderClaim>
{
    public void Configure(EntityTypeBuilder<RenewalReminderClaim> builder)
    {
        builder.ToTable("RenewalReminderClaims");
        builder.HasKey(c => c.Id);
        builder.HasIndex(c => new { c.SubscriptionId, c.DaysBefore }).IsUnique();
    }
}

internal sealed class PaymentWebhookEventConfiguration: IEntityTypeConfiguration<PaymentWebhookEvent>
{
    public void Configure(EntityTypeBuilder<PaymentWebhookEvent> builder)
    {
        builder.ToTable("PaymentWebhookEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.ProviderEventId).HasMaxLength(128).IsUnicode(false).UseCollation(FridgeForkDbContext.BinaryCollation).IsRequired();
        builder.Property(e => e.Type).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(e => e.Error).HasMaxLength(2000);

        builder.HasIndex(e => e.ProviderEventId).IsUnique();
    }
}
