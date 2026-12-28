namespace FridgeFork.Importer.Copy;

/// <summary>One table <c>copy-catalogue</c> copies.</summary>
/// <param name="Name">Table name (schema <c>dbo</c>).</param>
/// <param name="SourceFilter">SQL condition on alias <c>t</c> that picks the rows to copy, or null for every row. Constant text only.</param>
internal sealed record CopiedTable(string Name, string? SourceFilter = null);

/// <summary>A column as the database catalogue describes it.</summary>
internal sealed record ColumnShape(
    string Table,
    string Name,
    string Type,
    bool IsNullable,
    bool IsComputed,
    bool IsPrimaryKey,
    IReadOnlyList<string> References)
{
    /// <summary>Computed and rowversion columns are produced by the database and can never be inserted.</summary>
    public bool IsDatabaseGenerated => IsComputed || string.Equals(Type, "timestamp", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The one place that says what <c>copy-catalogue</c> may move between databases (deployment plan section 5.1; the table
/// lists were approved by the user on 2026-12-24). Every table of the model is on exactly one list, or the command
/// refuses to run.
/// </summary>
internal static class CatalogueCopyPlan
{
    // Catalogue recipes only. AuthorId alone is not enough: erasing an account anonymises the user's public recipes
    // (AuthorId = null) but leaves Origin = User.
    private const string CatalogueRecipe =
        "r.[AuthorId] IS NULL AND r.[Origin] = 'Catalogue' AND NOT EXISTS (SELECT 1 FROM [dbo].[UserRecipeSubmissions] AS s WHERE s.[RecipeId] = r.[Id])";

    private const string ChildOfCatalogueRecipe =
        "EXISTS (SELECT 1 FROM [dbo].[Recipes] AS r WHERE r.[Id] = t.[RecipeId] AND " + CatalogueRecipe + ")";

    /// <summary>The copied tables, in foreign-key order (parents first).</summary>
    public static readonly IReadOnlyList<CopiedTable> Copied =
    [
        new("NutritionSources"),
        new("FoodNutrition"),
        new("FoodNutritionNames"),
        new("FoodPortions"),
        new("Products"),
        new("ProductTranslations"),
        new("ProductNutritionProfiles"),
        new("ProductUnitWeights"),
        new("Retailers"),
        new("Recipes", CatalogueRecipe.Replace("r.[", "t.[", StringComparison.Ordinal)),
        new("RecipeTranslations", ChildOfCatalogueRecipe),
        new("RecipeIngredients", ChildOfCatalogueRecipe),
        new("RecipeIngredientTranslations",
            "EXISTS (SELECT 1 FROM [dbo].[RecipeIngredients] AS i INNER JOIN [dbo].[Recipes] AS r ON r.[Id] = i.[RecipeId] WHERE i.[Id] = t.[RecipeIngredientId] AND " + CatalogueRecipe + ")"),
        new("RecipeSteps", ChildOfCatalogueRecipe),
        new("RecipeStepTranslations",
            "EXISTS (SELECT 1 FROM [dbo].[RecipeSteps] AS p INNER JOIN [dbo].[Recipes] AS r ON r.[Id] = p.[RecipeId] WHERE p.[Id] = t.[RecipeStepId] AND " + CatalogueRecipe + ")"),
        new("RecipeNutrition", ChildOfCatalogueRecipe),
    ];

    /// <summary>Never copied: personal data (GDPR).</summary>
    public static readonly IReadOnlyList<string> PersonalData =
    [
        "AspNetUsers", "AspNetRoles", "AspNetUserRoles", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserTokens",
        "AspNetRoleClaims", "RefreshTokens", "UserConsents",
        "Organizations", "OrganizationFeatureOverrides", "RetailerAccessGrants", "UserShoppingPreferences",
        "Subscriptions", "SubscriptionPayments", "ImmediateStartConsents", "WithdrawalRequests", "Refunds",
        "PaymentWebhookEvents", "RenewalReminderClaims",
        "Fridges", "UserFridgeItems", "FridgeScans", "FridgeScanDetections", "SpinUses",
        "SavedRecipes", "SavedMenus", "KitchenMenus", "KitchenMenuItems", "Cookbooks", "CookbookEntries", "MealPlanEntries",
        "ShoppingListItems", "ShoppingListItemSources", "ShoppingListRecipes",
        "Comments", "RecipeRatings", "Reports", "UserRecipeSubmissions",
    ];

    /// <summary>Never copied: logs and history.</summary>
    public static readonly IReadOnlyList<string> LogsAndHistory =
        ["AuditLogs", "AiCallLogs", "ApprovalBatches", "RecipeRevisions", "RecipeNutritionHistory"];

    /// <summary>Never copied: each environment has its own.</summary>
    public static readonly IReadOnlyList<string> PerEnvironment =
        ["AiModels", "AiFeatureRoutes", "AiSettings", "AiModelTestRuns", "FeatureSwitches", "DataProtectionKeys", "__EFMigrationsHistory"];

    public static IEnumerable<string> NeverCopied => PersonalData.Concat(LogsAndHistory).Concat(PerEnvironment);

    /// <summary>Columns left empty (NULL) in the copy: who wrote, reviewed, edited, hid or deleted a row, and the approval batch.</summary>
    public static readonly IReadOnlyList<(string Table, string Column)> EmptiedIdentity =
    [
        ("Products", "AllergensReviewedBy"),
        ("ProductNutritionProfiles", "ReviewedBy"),
        ("Recipes", "AuthorId"), // already NULL for every copied recipe (the row filter)
        ("Recipes", "DeletedBy"),
        ("RecipeTranslations", "ReviewedBy"),
        ("RecipeTranslations", "ApprovalBatchId"),
        ("RecipeNutrition", "HiddenBy"),
        ("RecipeNutrition", "ReviewAcceptedBy"),
    ];

    /// <summary>Free text written by staff about a person's content that the application does not need in a new database.</summary>
    public static readonly IReadOnlyList<(string Table, string Column)> EmptiedStaffText =
    [
        ("Recipes", "ModerationNote"),
    ];

    public static IEnumerable<(string Table, string Column)> Emptied => EmptiedIdentity.Concat(EmptiedStaffText);

    public static bool IsEmptied(string table, string column) =>
        Emptied.Any(e => string.Equals(e.Table, table, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.Column, column, StringComparison.OrdinalIgnoreCase));

    /// <summary>The tables on no list (or on both), by name. Anything here stops the command.</summary>
    public static IReadOnlyList<string> Unclassified(IEnumerable<string> tables)
    {
        var copied = Copied.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var never = NeverCopied.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return tables
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(t => copied.Contains(t) == never.Contains(t))
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The columns of copied tables that look like a reference to a person or an approval batch and are not emptied:
    /// a foreign key to a table that is not copied, a uniqueidentifier that is neither a key nor a foreign key to a
    /// copied table, or a telling name. Anything here stops the command, so a future column cannot leak.
    /// </summary>
    public static IReadOnlyList<string> Leaks(IEnumerable<ColumnShape> columns)
    {
        var copied = Copied.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leaks = new List<string>();
        foreach (var column in columns.Where(c => copied.Contains(c.Table) && !IsEmptied(c.Table, c.Name) && !c.IsDatabaseGenerated))
        {
            string? reason = null;
            if (column.References.FirstOrDefault(r => !copied.Contains(r)) is { } outside)
            {
                reason = $"foreign key to {outside}, which is not copied";
            }
            else if (string.Equals(column.Type, "uniqueidentifier", StringComparison.OrdinalIgnoreCase)
                && !column.IsPrimaryKey && column.References.Count == 0)
            {
                reason = "a uniqueidentifier that is neither a key nor a foreign key to a copied table";
            }
            else if (column.Name.EndsWith("By", StringComparison.Ordinal)
                || new[] { "User", "Author", "Owner", "Organization", "Batch" }.Any(w => column.Name.Contains(w, StringComparison.Ordinal)))
            {
                reason = "its name points to a person or an approval batch";
            }

            if (reason is not null)
            {
                leaks.Add($"{column.Table}.{column.Name}: {reason}");
            }
        }

        return leaks;
    }
}
