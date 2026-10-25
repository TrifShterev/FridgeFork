using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

/// <summary>Maps the <see cref="Quantity"/> value object to the columns Amount, AmountMax and Unit.</summary>
internal static class QuantityMapping
{
    public static void Configure(ComplexPropertyBuilder<Quantity> quantity)
    {
        quantity.Property(q => q.Amount).HasColumnName("Amount").HasPrecision(10, 3);
        quantity.Property(q => q.AmountMax).HasColumnName("AmountMax").HasPrecision(10, 3);
        quantity.Property(q => q.Unit).HasColumnName("Unit");
    }
}
