namespace FridgeFork.Domain.Recipes;

/// <summary>Menu position. Menus are built from one Starter, one Main and one Dessert.</summary>
public enum Course
{
    Starter = 0,
    Main = 1,
    Dessert = 2,
    Side = 3,

    /// <summary>Drinks and cocktails; never part of a generated menu.</summary>
    Drink = 4,
}

public enum Difficulty
{
    Easy = 0,
    Medium = 1,
    Hard = 2,
}

public enum Origin
{
    /// <summary>Imported from the Bulgarian source catalogue.</summary>
    Catalogue = 0,

    /// <summary>Found by the AI web engine.</summary>
    Web = 1,

    /// <summary>Written by a registered user.</summary>
    User = 2,
}

/// <summary>Publication state. Catalogue recipes are Public, but each language shows only once approved.</summary>
public enum Visibility
{
    Private = 0,
    Pending = 1,
    Public = 2,
    Rejected = 3,
}

/// <summary>Outcome of the background search for a stock photo of a recipe without a photo.</summary>
public enum RecipeImageSearchStatus
{
    /// <summary>No search has run yet (the default for every recipe).</summary>
    NotSearched = 0,

    /// <summary>A photo was found and stored (<c>Recipe.ImageKey</c> is set).</summary>
    Matched = 1,

    /// <summary>The search ran but no fitting photo exists; retried after a long delay.</summary>
    NoMatch = 2,

    /// <summary>The search or the download failed; retried later.</summary>
    Failed = 3,

    /// <summary>Set by an admin upload; the stock-photo worker never replaces it.</summary>
    Uploaded = 4,
}

/// <summary>Where a recipe's course and cuisine came from.</summary>
public enum ClassificationStatus
{
    /// <summary>Not classified yet.</summary>
    Unclassified = 0,

    /// <summary>Derived from source fields (the source category) by the importer.</summary>
    Source = 1,

    /// <summary>Suggested by the AI classifier.</summary>
    Suggested = 2,

    /// <summary>Confirmed by an admin (or chosen by the author of a user recipe).</summary>
    Confirmed = 3,
}
