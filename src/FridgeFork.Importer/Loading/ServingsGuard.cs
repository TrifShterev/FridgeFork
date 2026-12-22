using FridgeFork.Domain.Recipes;

namespace FridgeFork.Importer.Loading;

/// <summary>Which serving counts a re-import must leave alone (nutrition plan section 5.6).</summary>
internal static class ServingsGuard
{
    /// <summary>True for SourceText, AiVerified, AiCorrected and Admin: the value was checked or set on purpose.</summary>
    public static bool IsProtected(ServingsSource source) =>
        source is ServingsSource.SourceText or ServingsSource.AiVerified or ServingsSource.AiCorrected or ServingsSource.Admin;
}
