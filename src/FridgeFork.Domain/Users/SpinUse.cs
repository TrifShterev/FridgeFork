namespace FridgeFork.Domain.Users;

/// <summary>
/// One charged "Spin the fork!" of a signed-in user: the ledger behind the recipe and menu spin limits of each plan,
/// counted over a rolling 24-hour window. Round 0 (the first results) is never recorded.
/// </summary>
public class SpinUse
{
    public const string RecipeKind = "recipe";

    public const string MenuKind = "menu";

    public long Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary><see cref="RecipeKind"/> or <see cref="MenuKind"/>.</summary>
    public string Kind { get; set; } = RecipeKind;

    /// <summary>SHA-256 (32 bytes) of the normalised fridge search: products with quantities, time filter, diets.</summary>
    public required byte[] QueryKey { get; set; }

    /// <summary>The spin round, 1 to 255.</summary>
    public byte Round { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }
}
