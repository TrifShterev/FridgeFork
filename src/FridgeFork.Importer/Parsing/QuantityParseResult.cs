using FridgeFork.Domain.Common;

namespace FridgeFork.Importer.Parsing;

/// <summary>How a source quantity string was understood.</summary>
public enum QuantityParseKind
{
    /// <summary>Null or blank.</summary>
    Empty,

    /// <summary>A number and a unit: "200 г", "2 - 3 с.л.".</summary>
    Measured,

    /// <summary>A number without a unit, read as pieces: "2", "1 сухо чушле".</summary>
    ImpliedPiece,

    /// <summary>A unit without a number: "щипка" (1 pinch), "няколко стръка".</summary>
    UnitOnly,

    /// <summary>"на вкус".</summary>
    ToTaste,

    /// <summary>A known amount-less phrase: "за пържене", "по желание", "колкото поеме".</summary>
    Phrase,

    /// <summary>Not understood. The whole text is kept as the note.</summary>
    Unparsed,
}

/// <summary>
/// The parsed form of a source quantity string. <see cref="Note"/> keeps the leftover free text
/// in its original case ("разбит", "(50 г)"); it is stored as the BG ingredient note.
/// </summary>
public sealed record QuantityParseResult(Quantity Quantity, string? Note, bool IsOptional, QuantityParseKind Kind)
{
    /// <summary>Everything except <see cref="QuantityParseKind.Unparsed"/>.</summary>
    public bool IsParsed => Kind != QuantityParseKind.Unparsed;
}
