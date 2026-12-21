using System.Text;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Importer.Pipeline;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>Synonym carrying in export-shop-hints / import-shop-hints: pure Build, Serialize and Apply rules. No database.</summary>
public sealed class ShopHintSynonymTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    private static ShopHintSourceTranslation Tr(Language lang, string name, TranslationStatus status, params string[] syn) =>
        new(lang, name, status, null, null, syn);

    private static ShopHintFile Build(params ShopHintSourceTranslation[] tr) =>
        ShopHintTransfer.Build([new ShopHintSourceProduct("a", true, null, null, tr)], Now);

    private static ProductTranslation Row(Language lang, string name, params string[] syn) =>
        new() { Lang = lang, Name = name, Status = TranslationStatus.Reviewed, Synonyms = [.. syn], UpdatedAt = DateTime.UnixEpoch };

    private static Product Prod(params ProductTranslation[] rows)
    {
        var p = new Product { Id = Guid.NewGuid(), ExternalId = "a" };
        foreach (var r in rows)
        {
            r.ProductId = p.Id;
            p.Translations.Add(r);
        }

        return p;
    }

    private static ShopHintProduct Entry(Dictionary<string, string[]>? syn, Dictionary<string, string>? names = null) =>
        new("a",
            names is null ? null : new SortedDictionary<string, string>(names),
            null,
            null,
            syn is null ? null : new SortedDictionary<string, string[]>(syn));

    // ---- export

    [Fact]
    public void Build_ExportsNonEmptyListsPerLanguage_AndOmitsEmptyOnes_AcrossAllStatuses()
    {
        var file = Build(
            Tr(Language.Bg, "Мляко", TranslationStatus.Source, "кисело"),
            Tr(Language.En, "Milk", TranslationStatus.Draft, "dairy", "white"),
            Tr(Language.Fi, "Maito", TranslationStatus.Machine));

        var syn = file.Products.Single().Synonyms!;
        syn.Keys.ShouldBe(["bg", "en"]);
        syn["bg"].ShouldBe(["кисело"]);
        syn["en"].ShouldBe(["dairy", "white"]);
    }

    [Fact]
    public void Build_NoSynonymsAnywhere_GivesNullSynonyms()
    {
        Build(Tr(Language.En, "Milk", TranslationStatus.Reviewed)).Products.Single().Synonyms.ShouldBeNull();
    }

    [Fact]
    public void Build_OrderIsDeterministic_AndSerializeIsStable()
    {
        var one = Build(Tr(Language.Fi, "M", TranslationStatus.Reviewed, "z"), Tr(Language.Bg, "Б", TranslationStatus.Source, "y"), Tr(Language.En, "E", TranslationStatus.Reviewed, "x"));
        var two = Build(Tr(Language.En, "E", TranslationStatus.Reviewed, "x"), Tr(Language.Bg, "Б", TranslationStatus.Source, "y"), Tr(Language.Fi, "M", TranslationStatus.Reviewed, "z"));

        one.Products.Single().Synonyms!.Keys.ShouldBe(["bg", "en", "fi"]);
        ShopHintTransfer.Serialize(one).ShouldBe(ShopHintTransfer.Serialize(two));
    }

    [Fact]
    public void Serialize_RoundTripsSynonyms_AndKeepsFormatVersion1()
    {
        var file = Build(Tr(Language.Bg, "Мляко", TranslationStatus.Source, "кисело мляко"));

        var back = ShopHintTransfer.Deserialize(ShopHintTransfer.Serialize(file));

        back.Header.FormatVersion.ShouldBe(1);
        back.Products.Single().Synonyms!["bg"].ShouldBe(["кисело мляко"]);
    }

    [Fact]
    public void Deserialize_FileWithoutSynonyms_HasNullSynonyms()
    {
        const string json = """{"header":{"formatVersion":1,"exportedAtUtc":"2026-12-05T00:00:00Z","note":"n","counts":{"products":1,"names":1,"terms":0,"packs":0}},"products":[{"externalId":"a","names":{"en":"Milk"}}]}""";

        ShopHintTransfer.Deserialize(Encoding.UTF8.GetBytes(json)).Products.Single().Synonyms.ShouldBeNull();
    }

    // ---- import (Apply)

    [Fact]
    public void Apply_SetsExactList_TrimmedEmptiesDropped_CaseInsensitiveDedup()
    {
        var p = Prod(Row(Language.En, "milk", "old1", "old2"));

        var r = ShopHintTransfer.Apply(p, Entry(new() { ["en"] = ["  Dairy ", "", "   ", "dairy", "DAIRY", "white"] }), Now);

        p.Translations.Single().Synonyms.ShouldBe(["Dairy", "white"]);
        r.Synonyms.ShouldBe(1);
        r.Changed.ShouldBeTrue();
        p.Translations.Single().UpdatedAt.ShouldBe(Now);
    }

    [Fact]
    public void Apply_EmptyListInFile_ClearsSynonyms()
    {
        var p = Prod(Row(Language.En, "milk", "old"));

        ShopHintTransfer.Apply(p, Entry(new() { ["en"] = [] }), Now).Synonyms.ShouldBe(1);

        p.Translations.Single().Synonyms.ShouldBeEmpty();
    }

    [Fact]
    public void Apply_LanguageAbsentFromFile_IsUntouched()
    {
        var bg = Row(Language.Bg, "мляко", "keep");
        var en = Row(Language.En, "milk", "old");
        var p = Prod(bg, en);

        ShopHintTransfer.Apply(p, Entry(new() { ["en"] = ["new"] }), Now);

        bg.Synonyms.ShouldBe(["keep"]);
        bg.UpdatedAt.ShouldBe(DateTime.UnixEpoch);
        en.Synonyms.ShouldBe(["new"]);
    }

    [Fact]
    public void Apply_NullSynonymsEntry_TouchesNothing()
    {
        var p = Prod(Row(Language.En, "milk", "keep"));

        var r = ShopHintTransfer.Apply(p, Entry(null), Now);

        r.Changed.ShouldBeFalse();
        r.Synonyms.ShouldBe(0);
        p.Translations.Single().Synonyms.ShouldBe(["keep"]);
    }

    [Fact]
    public void Apply_SecondTime_ChangesNothing()
    {
        var p = Prod(Row(Language.En, "milk", "old"));
        var entry = Entry(new() { ["en"] = ["a", "B"] });

        var first = ShopHintTransfer.Apply(p, entry, Now);
        var second = ShopHintTransfer.Apply(p, entry, Now.AddHours(1));

        first.Synonyms.ShouldBe(1);
        second.Changed.ShouldBeFalse();
        p.Translations.Single().UpdatedAt.ShouldBe(Now);
    }

    [Fact]
    public void Apply_MissingRow_WithoutName_IsSkipped()
    {
        var p = Prod();

        var r = ShopHintTransfer.Apply(p, Entry(new() { ["fi"] = ["maitotuote"] }), Now);

        p.Translations.ShouldBeEmpty();
        r.Changed.ShouldBeFalse();
    }

    [Fact]
    public void Apply_MissingRow_WithName_IsCreatedWithSynonyms()
    {
        var p = Prod();

        var r = ShopHintTransfer.Apply(p, Entry(new() { ["fi"] = ["maitotuote", "Maitotuote"] }, new() { ["fi"] = "maito" }), Now);

        var row = p.Translations.Single();
        row.Name.ShouldBe("maito");
        row.Synonyms.ShouldBe(["maitotuote"]);
        r.Names.ShouldBe(1);
        r.Synonyms.ShouldBe(1);
    }

    [Fact]
    public void Apply_UnknownLanguageCode_IsIgnored()
    {
        var p = Prod(Row(Language.En, "milk", "keep"));

        ShopHintTransfer.Apply(p, Entry(new() { ["xx"] = ["z"] }), Now).Changed.ShouldBeFalse();
    }

    [Fact]
    public void ImportSummary_PrintsSynonymCount()
    {
        var w = new StringWriter();
        new ShopHintImportSummary { SynonymsChanged = 7 }.Print(w, dryRun: false);

        w.ToString().ShouldContain("synonym lists changed 7");
    }
}
