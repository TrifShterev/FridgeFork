using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Retailers;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>ShopHintTransferRunner (export/import) against a real SQL Server. Never touches the dev database.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class ShopHintTransferRunnerTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateTime Now = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Guid Id(int n) => new(n, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]);

    private static ProductTranslation Tr(Language l, string name, TranslationStatus s, string? term = null, ShopHintStatus? ts = null) =>
        new() { Lang = l, Name = name, Status = s, ShopSearchTerm = term, ShopSearchTermStatus = ts, UpdatedAt = Now, Synonyms = ["syn"] };

    private async Task AddAsync(int n, string? externalId, ProductTranslation[] tr, Quantity? pack = null, ShopHintStatus? packStatus = null)
    {
        await using var db = database.CreateDbContext();
        var p = new Product { Id = Id(n), ExternalId = externalId, Category = ProductCategory.Vegetables, Status = ProductStatus.Active, CreatedAt = Now, UpdatedAt = Now, TypicalPack = pack, TypicalPackStatus = packStatus };
        foreach (var t in tr)
        {
            p.Translations.Add(t);
        }

        db.Products.Add(p);
        await db.SaveChangesAsync(Token);
    }

    private async Task<ShopHintFile> ExportAsync()
    {
        await using var db = database.CreateDbContext();
        return (await ShopHintTransferRunner.ExportAsync(db, Now, Token)).File;
    }

    private async Task<ShopHintImportSummary> ImportAsync(ShopHintFile file, bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        return await ShopHintTransferRunner.ImportAsync(db, file, dryRun, Now, Token);
    }

    private static ShopHintFile FileOf(params ShopHintProduct[] products) =>
        new(new ShopHintFileHeader(1, Now, "n", new ShopHintFileCounts(products.Length, 0, 0, 0)), [.. products]);

    private static ShopHintProduct Entry(string id, string? fiName = null, string? fiTerm = null, ShopHintPack? pack = null) =>
        new(id,
            fiName is null ? null : new SortedDictionary<string, string> { ["fi"] = fiName },
            fiTerm is null ? null : new SortedDictionary<string, string> { ["fi"] = fiTerm },
            pack);

    private static string Content(ShopHintFile f) => System.Text.Encoding.UTF8.GetString(ShopHintTransfer.Serialize(f with { Header = f.Header with { ExportedAtUtc = default } }));

    [Fact]
    public async Task Export_ReadsAuditRowsByStringTargetId_AndSkipsProductsWithoutExternalId()
    {
        await AddAsync(1, "en:edited", [Tr(Language.En, "Edited", TranslationStatus.Reviewed)]);
        await AddAsync(2, "en:plain", [Tr(Language.En, "Plain", TranslationStatus.Reviewed)]);
        await AddAsync(3, null, [Tr(Language.En, "NoId", TranslationStatus.Reviewed, "t", ShopHintStatus.Reviewed)]);
        await AddAsync(4, "en:wrongaction", [Tr(Language.En, "W", TranslationStatus.Reviewed)]);
        await using (var db = database.CreateDbContext())
        {
            db.AuditLogs.Add(new AuditLog { Action = "products.names-updated", TargetType = "Product", TargetId = Id(1).ToString(), At = Now });
            db.AuditLogs.Add(new AuditLog { Action = "products.names-updated", TargetType = "Product", TargetId = Id(3).ToString(), At = Now });
            db.AuditLogs.Add(new AuditLog { Action = "products.other", TargetType = "Product", TargetId = Id(4).ToString(), At = Now });
            await db.SaveChangesAsync(Token);
        }

        await using var read = database.CreateDbContext();
        var (file, skipped) = await ShopHintTransferRunner.ExportAsync(read, Now, Token);

        file.Products.Select(p => p.ExternalId).ShouldBe(["en:edited"]);
        skipped.ShouldBe(1);
    }

    [Fact]
    public async Task Import_UnknownExternalIds_AreReported_AndNoProductsCreated()
    {
        await AddAsync(1, "en:known", [Tr(Language.Fi, "x", TranslationStatus.Draft)]);

        var s = await ImportAsync(FileOf(Entry("en:known", fiName: "y"), Entry("en:ghost", fiName: "z")));

        s.Matched.ShouldBe(1);
        s.Unknown.ShouldBe(1);
        s.UnknownIds.ShouldBe(["en:ghost"]);
        await using var db = database.CreateDbContext();
        (await db.Products.CountAsync(Token)).ShouldBe(1);
    }

    [Fact]
    public async Task Import_MoreThanOneBatch_AppliesEverything()
    {
        const int n = ShopHintTransferRunner.BatchSize * 2 + 37;
        await using (var db = database.CreateDbContext())
        {
            for (var i = 1; i <= n; i++)
            {
                var p = new Product { Id = Id(i), ExternalId = $"en:p{i:D4}", Category = ProductCategory.Vegetables, Status = ProductStatus.Active, CreatedAt = Now, UpdatedAt = Now };
                p.Translations.Add(Tr(Language.Fi, "old" + i, TranslationStatus.Draft, "old", ShopHintStatus.Draft));
                db.Products.Add(p);
            }

            await db.SaveChangesAsync(Token);
        }

        var entries = Enumerable.Range(1, n).Select(i => Entry($"en:p{i:D4}", fiName: "new" + i, fiTerm: "term" + i, pack: new ShopHintPack(100, "Gram"))).Append(Entry("en:nope")).ToArray();
        var s = await ImportAsync(FileOf(entries));

        s.Matched.ShouldBe(n);
        s.Unknown.ShouldBe(1);
        s.NamesChanged.ShouldBe(n);
        s.TermsSet.ShouldBe(n);
        s.PacksSet.ShouldBe(n);
        await using var read = database.CreateDbContext();
        (await read.ProductTranslations.CountAsync(t => t.Status == TranslationStatus.Reviewed && t.ShopSearchTermStatus == ShopHintStatus.Reviewed, Token)).ShouldBe(n);
        (await read.Products.CountAsync(p => p.TypicalPackStatus == ShopHintStatus.Reviewed, Token)).ShouldBe(n);
    }

    [Fact]
    public async Task Import_DryRun_ReportsButWritesNothing()
    {
        await AddAsync(1, "en:a", [Tr(Language.Fi, "old", TranslationStatus.Draft, "oldterm", ShopHintStatus.Draft)]);

        var s = await ImportAsync(FileOf(Entry("en:a", fiName: "new", fiTerm: "newterm", pack: new ShopHintPack(1, "Litre"))), dryRun: true);

        s.NamesChanged.ShouldBe(1);
        s.TermsSet.ShouldBe(1);
        s.PacksSet.ShouldBe(1);
        await using var db = database.CreateDbContext();
        var p = await db.Products.Include(x => x.Translations).SingleAsync(Token);
        var row = p.Translations.Single();
        row.Name.ShouldBe("old");
        row.Status.ShouldBe(TranslationStatus.Draft);
        row.ShopSearchTerm.ShouldBe("oldterm");
        row.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
        p.TypicalPack.ShouldBeNull();
    }

    [Fact]
    public async Task Import_ThenReimport_ChangesNothing()
    {
        await AddAsync(1, "en:a", [Tr(Language.Fi, "old", TranslationStatus.Draft, "o", ShopHintStatus.Draft)]);
        var file = FileOf(Entry("en:a", fiName: "new", fiTerm: "term", pack: new ShopHintPack(500, "Gram")));

        var first = await ImportAsync(file);
        var second = await ImportAsync(file);

        first.Unchanged.ShouldBe(0);
        second.Matched.ShouldBe(1);
        second.Unchanged.ShouldBe(1);
        (second.NamesChanged + second.TermsSet + second.PacksSet).ShouldBe(0);
    }

    [Fact]
    public async Task Import_KeepsSynonyms_AndSourceStatus_AndLeavesUnlistedDraftsAlone()
    {
        await AddAsync(1, "en:a",
            [Tr(Language.Bg, "стар", TranslationStatus.Source), Tr(Language.Fi, "x", TranslationStatus.Draft, "draft", ShopHintStatus.Draft)],
            Quantity.Of(1, Unit.Litre), ShopHintStatus.Draft);
        var entry = new ShopHintProduct("en:a", new SortedDictionary<string, string> { ["bg"] = "нов" }, null, null);

        await ImportAsync(FileOf(entry));

        await using var db = database.CreateDbContext();
        var p = await db.Products.Include(x => x.Translations).SingleAsync(Token);
        var bg = p.Translations.Single(t => t.Lang == Language.Bg);
        bg.Name.ShouldBe("нов");
        bg.Status.ShouldBe(TranslationStatus.Source);
        bg.Synonyms.ShouldBe(["syn"]);
        var fi = p.Translations.Single(t => t.Lang == Language.Fi);
        fi.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
        fi.Status.ShouldBe(TranslationStatus.Draft);
        p.TypicalPackStatus.ShouldBe(ShopHintStatus.Draft);
    }

    private static ShopHintProduct SynEntry(string id, params (string Lang, string[] List)[] syn) =>
        new(id, null, null, null, new SortedDictionary<string, string[]>(syn.ToDictionary(s => s.Lang, s => s.List)));

    [Fact]
    public async Task Import_Synonyms_SetExactList_CountThem_AndSecondImportChangesNothing()
    {
        await AddAsync(1, "en:a", [Tr(Language.En, "milk", TranslationStatus.Reviewed), Tr(Language.Bg, "мляко", TranslationStatus.Source)]);
        var file = FileOf(SynEntry("en:a", ("en", [" dairy ", "Dairy", "", "white"])));

        var first = await ImportAsync(file);
        var second = await ImportAsync(file);

        first.SynonymsChanged.ShouldBe(1);
        second.SynonymsChanged.ShouldBe(0);
        second.Unchanged.ShouldBe(1);
        await using var db = database.CreateDbContext();
        var p = await db.Products.Include(x => x.Translations).SingleAsync(Token);
        p.Translations.Single(t => t.Lang == Language.En).Synonyms.ShouldBe(["dairy", "white"]);
        p.Translations.Single(t => t.Lang == Language.Bg).Synonyms.ShouldBe(["syn"]);
    }

    [Fact]
    public async Task Import_Synonyms_DryRun_WritesNothing()
    {
        await AddAsync(1, "en:a", [Tr(Language.En, "milk", TranslationStatus.Reviewed)]);

        var s = await ImportAsync(FileOf(SynEntry("en:a", ("en", ["new"]))), dryRun: true);

        s.SynonymsChanged.ShouldBe(1);
        await using var db = database.CreateDbContext();
        (await db.ProductTranslations.SingleAsync(Token)).Synonyms.ShouldBe(["syn"]);
    }

    [Fact]
    public async Task Import_Synonyms_MissingRow_SkippedWithoutName_CreatedWithName()
    {
        await AddAsync(1, "en:a", [Tr(Language.En, "milk", TranslationStatus.Reviewed)]);
        await AddAsync(2, "en:b", [Tr(Language.En, "bread", TranslationStatus.Reviewed)]);
        var withName = SynEntry("en:b", ("fi", ["leipä"])) with { Names = new SortedDictionary<string, string> { ["fi"] = "leipa" } };

        await ImportAsync(FileOf(SynEntry("en:a", ("fi", ["maitotuote"])), withName));

        await using var db = database.CreateDbContext();
        var products = await db.Products.Include(x => x.Translations).ToListAsync(Token);
        products.Single(p => p.ExternalId == "en:a").Translations.Count.ShouldBe(1);
        var fi = products.Single(p => p.ExternalId == "en:b").Translations.Single(t => t.Lang == Language.Fi);
        fi.Name.ShouldBe("leipa");
        fi.Synonyms.ShouldBe(["leipä"]);
    }

    [Fact]
    public async Task Export_IncludesSynonymsOfEveryStatus_ThenImportIntoCleanDatabaseRestoresThem()
    {
        await AddAsync(1, "en:a", [Tr(Language.En, "milk", TranslationStatus.Draft, "t", ShopHintStatus.Reviewed), Tr(Language.Bg, "мляко", TranslationStatus.Source)]);
        var exported = await ExportAsync();
        exported.Products.Single().Synonyms!.Keys.ShouldBe(["bg", "en"]);

        await database.ResetAsync();
        await AddAsync(1, "en:a", [Tr(Language.En, "milk", TranslationStatus.Draft), Tr(Language.Bg, "мляко", TranslationStatus.Source)]);
        await using (var edit = database.CreateDbContext())
        {
            foreach (var t in await edit.ProductTranslations.ToListAsync(Token))
            {
                t.Synonyms = [];
            }

            await edit.SaveChangesAsync(Token);
        }

        await ImportAsync(ShopHintTransfer.Deserialize(ShopHintTransfer.Serialize(exported)));

        await using var db = database.CreateDbContext();
        (await db.ProductTranslations.ToListAsync(Token)).ShouldAllBe(t => t.Synonyms.Count == 1 && t.Synonyms[0] == "syn");
    }

    [Fact]
    public async Task ExportImportIntoCleanDatabase_ThenExport_GivesSameContent()
    {
        await AddAsync(1, "en:milk", [Tr(Language.Bg, "мляко", TranslationStatus.Source, "мляко", ShopHintStatus.Reviewed), Tr(Language.Fi, "maito", TranslationStatus.Reviewed, "maito", ShopHintStatus.Reviewed), Tr(Language.En, "milk", TranslationStatus.Draft)],
            Quantity.Of(1, Unit.Litre), ShopHintStatus.Reviewed);
        await AddAsync(2, "en:bread", [Tr(Language.En, "bread", TranslationStatus.Reviewed, "bread", ShopHintStatus.Reviewed)]);
        await AddAsync(3, "en:draftonly", [Tr(Language.En, "d", TranslationStatus.Draft, "d", ShopHintStatus.Draft)]);
        var exported = await ExportAsync();
        exported.Products.Count.ShouldBe(2);
        var bytes = ShopHintTransfer.Serialize(exported);

        // second clean database: same schema, products present (with Source names) but nothing reviewed
        await database.ResetAsync();
        await AddAsync(1, "en:milk", [Tr(Language.Bg, "мляко", TranslationStatus.Source), Tr(Language.Fi, "x", TranslationStatus.Draft, "t", ShopHintStatus.Draft), Tr(Language.En, "milk", TranslationStatus.Draft)]);
        await AddAsync(2, "en:bread", [Tr(Language.En, "bread", TranslationStatus.Draft)]);
        await AddAsync(3, "en:draftonly", [Tr(Language.En, "d", TranslationStatus.Draft, "d", ShopHintStatus.Draft)]);
        await ImportAsync(ShopHintTransfer.Deserialize(bytes));
        var again = await ExportAsync();

        Content(again).ShouldBe(Content(exported));
    }
}
