using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FridgeFork.Infrastructure.Persistence.Conventions;

/// <summary>
/// Stores DateTime values as UTC and marks values read back as <see cref="DateTimeKind.Utc"/>,
/// so the API serialises them with a "Z" suffix.
/// </summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
