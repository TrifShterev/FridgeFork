using FridgeFork.Importer.Copy;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Copy;

/// <summary>The table lists and the leak guard of <c>copy-catalogue</c>; no database (the model is built, never opened).</summary>
public sealed class CatalogueCopyPlanTests
{
    private const string HistoryTable = "__EFMigrationsHistory";

    private static List<string> ModelTables()
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer("Server=nowhere;Database=none;Integrated Security=true", enableRetryOnFailure: false);
        using var db = new FridgeForkDbContext(options.Options);
        return db.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct().Append(HistoryTable).ToList();
    }

    private static ColumnShape Column(
        string table, string name, string type = "nvarchar", bool primaryKey = false, bool computed = false, params string[] references) =>
        new(table, name, type, IsNullable: true, computed, primaryKey, references);

    [Fact]
    public void EveryModelTableAndTheHistory_IsOnExactlyOneList()
    {
        var tables = ModelTables();

        CatalogueCopyPlan.Unclassified(tables).ShouldBeEmpty();

        var listed = CatalogueCopyPlan.Copied.Select(c => c.Name).Concat(CatalogueCopyPlan.NeverCopied).ToList();
        listed.Count.ShouldBe(listed.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "a table is listed twice");
        listed.Except(tables, StringComparer.OrdinalIgnoreCase).ShouldBeEmpty("a listed table is not in the model");
    }

    [Fact]
    public void ATableOnNoList_IsReported()
    {
        CatalogueCopyPlan.Unclassified(["Products", "SomethingNew"]).ShouldBe(["SomethingNew"]);
    }

    [Theory]
    [InlineData("Recipes", "OwnerNote", "nvarchar")] // Owner
    [InlineData("Recipes", "CreatedBy", "nvarchar")] // *By
    [InlineData("Recipes", "ImportBatch", "int")] // Batch
    [InlineData("Products", "UserName", "nvarchar")]
    [InlineData("Products", "OrganizationRef", "int")]
    [InlineData("Products", "Sponsor", "uniqueidentifier")] // bare uniqueidentifier
    public void Leaks_FlagsAColumnThatMayPointToAPerson(string table, string name, string type)
    {
        CatalogueCopyPlan.Leaks([Column(table, name, type)]).ShouldHaveSingleItem().ShouldStartWith($"{table}.{name}:");
    }

    [Fact]
    public void Leaks_FlagsAForeignKeyToAUserTable()
    {
        var column = Column("Recipes", "Curator", "uniqueidentifier", references: "AspNetUsers");

        CatalogueCopyPlan.Leaks([column]).ShouldHaveSingleItem().ShouldContain("foreign key to AspNetUsers");
    }

    [Fact]
    public void Leaks_IgnoresKeys_CopiedReferences_EmptiedAndGeneratedColumns_AndUncopiedTables()
    {
        ColumnShape[] columns =
        [
            Column("Recipes", "Id", "uniqueidentifier", primaryKey: true),
            Column("RecipeSteps", "RecipeId", "uniqueidentifier", references: "Recipes"),
            Column("Recipes", "DeletedBy", "uniqueidentifier"),
            Column("Recipes", "SearchBy", computed: true),
            Column("Recipes", "RowBy", type: "timestamp"),
            Column("SavedRecipes", "UserId", "uniqueidentifier", references: "AspNetUsers"),
        ];

        CatalogueCopyPlan.Leaks(columns).ShouldBeEmpty();
    }
}
