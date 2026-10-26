namespace FridgeFork.Application.Common;

/// <summary>UTC <see cref="DateTime"/> (persistence) → <see cref="DateTimeOffset"/> (DTOs).</summary>
public static class Utc
{
    public static DateTimeOffset From(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc), TimeSpan.Zero);

    public static DateTimeOffset? From(DateTime? value) => value is { } v ? From(v) : null;
}
