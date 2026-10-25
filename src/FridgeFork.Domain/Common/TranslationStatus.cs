namespace FridgeFork.Domain.Common;

/// <summary>
/// Review state of one translation. A translation is shown only when it is <see cref="Source"/>,
/// <see cref="Reviewed"/>, or <see cref="Machine"/> on a Web or User recipe.
/// </summary>
public enum TranslationStatus
{
    /// <summary>The Bulgarian original (or the author's own language for user recipes).</summary>
    Source = 0,

    /// <summary>An AI draft of a catalogue translation, waiting for an admin.</summary>
    Draft = 1,

    /// <summary>Approved (and possibly edited) by an admin.</summary>
    Reviewed = 2,

    /// <summary>Automatic translation of a Web or User recipe, published without review.</summary>
    Machine = 3,
}
