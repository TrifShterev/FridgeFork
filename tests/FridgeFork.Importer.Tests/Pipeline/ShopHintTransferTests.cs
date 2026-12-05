using System.Text;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using FridgeFork.Importer;
using FridgeFork.Importer.Pipeline;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>Pure rules of export-shop-hints / import-shop-hints: Build, Serialize/Deserialize, Apply. No database.</summary>
public sealed class ShopHintTransferTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private static ShopHintSourceTranslation Tr(
        Language lang, string name, TranslationStatus status = TranslationStatus.Reviewed,
        string? term = null, ShopHintStatus? termStatus = null) => new(lang, name, status, term, termStatus);

    private static ShopHintSourceProduct Src(
        string id, bool audit = false, Quantity? pack = null, ShopHintStatus? packStatus = null, params ShopHintSourceTranslation[] tr) =>
        new(id, audit, pack, packStatus, tr);

    private static ShopHintFile BuildOne(ShopHintSourceProduct p) => ShopHintTransfer.Build([p], Now);

    // ---------------------------------------------------------------- Build

    [Fact]
    public void Build_ReviewedTermOnly_Includes()
    {
        var file = BuildOne(Src("a", tr: Tr(Language.Fi, "Maito", term: "maito", termStatus: ShopHintStatus.Reviewed)));

        var p = file.Products.ShouldHaveSingleItem();
        p.Terms!["fi"].ShouldBe("maito");
        p.Pack.ShouldBeNull();
    }

    [Fact]
    public void Build_ReviewedPackOnly_Includes()
    {
        var file = BuildOne(Src("a", pack: Quantity.Of(500m, Unit.Gram), packStatus: ShopHintStatus.Reviewed, tr: Tr(Language.Bg, "Брашно", TranslationStatus.Source)));

        var p = file.Products.ShouldHaveSingleItem();
        p.Pack.ShouldBe(new ShopHintPack(500m, "Gram"));
        p.Terms.ShouldBeNull();
    }

    [Fact]
    public void Build_AuditFlagOnly_Includes_WithNamesOnly()
    {
        var file = BuildOne(Src("a", audit: true, tr: Tr(Language.En, "Milk")));

        var p = file.Products.ShouldHaveSingleItem();
        p.Names!["en"].ShouldBe("Milk");
        p.Terms.ShouldBeNull();
        p.Pack.ShouldBeNull();
    }

    [Fact]
    public void Build_DraftTermsAndPacks_AreExcluded_AndProductWithNothingElseIsSkipped()
    {
        var file = BuildOne(Src("a", pack: Quantity.Of(1m, Unit.Litre), packStatus: ShopHintStatus.Draft,
            tr: Tr(Language.Fi, "Maito", term: "maito", termStatus: ShopHintStatus.Draft)));

        file.Products.ShouldBeEmpty();
    }

    [Fact]
    public void Build_DraftTermAlongsideReviewedPack_ExportsOnlyThePack()
    {
        var file = BuildOne(Src("a", pack: Quantity.Of(1m, Unit.Litre), packStatus: ShopHintStatus.Reviewed,
            tr: Tr(Language.Fi, "Maito", term: "maito", termStatus: ShopHintStatus.Draft)));

        var p = file.Products.ShouldHaveSingleItem();
        p.Terms.ShouldBeNull();
        p.Pack.ShouldNotBeNull();
    }

    [Fact]
    public void Build_OnlyReviewedAndSourceNames_AreExported()
    {
        var file = BuildOne(Src("a", audit: true,
            tr: [Tr(Language.Bg, "Мляко", TranslationStatus.Source), Tr(Language.En, "Milk", TranslationStatus.Draft), Tr(Language.Fi, "Maito", TranslationStatus.Machine)]));

        file.Products.Single().Names!.Keys.ShouldBe(["bg"]);
    }

    [Fact]
    public void Build_AllNamesDraftOrMachine_GivesNullNames()
    {
        var file = BuildOne(Src("a", audit: true, tr: Tr(Language.En, "Milk", TranslationStatus.Draft)));

        file.Products.Single().Names.ShouldBeNull();
    }

    [Fact]
    public void Build_RangedPack_IsExcluded()
    {
        var file = BuildOne(Src("a", pack: new Quantity(1m, 2m, Unit.Litre), packStatus: ShopHintStatus.Reviewed, tr: Tr(Language.Bg, "Мляко", TranslationStatus.Source)));

        file.Products.ShouldBeEmpty();
    }

    [Fact]
    public void Build_SortsByExternalIdOrdinal()
    {
        var file = ShopHintTransfer.Build(
            [Src("b", true), Src("B", true), Src("a", true), Src("en:z", true), Src("_x", true)], Now);

        file.Products.Select(p => p.ExternalId).ShouldBe(["B", "_x", "a", "b", "en:z"]);
    }

    [Fact]
    public void Build_HeaderCounts_MatchContent()
    {
        var file = ShopHintTransfer.Build(
        [
            Src("a", pack: Quantity.Of(1m, Unit.Litre), packStatus: ShopHintStatus.Reviewed,
                tr: [Tr(Language.Bg, "М", TranslationStatus.Source, "м", ShopHintStatus.Reviewed), Tr(Language.Fi, "Maito", term: "maito", termStatus: ShopHintStatus.Reviewed)]),
            Src("b", audit: true, tr: Tr(Language.En, "X")),
        ], Now);

        file.Header.FormatVersion.ShouldBe(1);
        file.Header.ExportedAtUtc.ShouldBe(Now);
        file.Header.Counts.ShouldBe(new ShopHintFileCounts(2, 3, 2, 1));
    }

    [Fact]
    public void Build_PackAmountIsNormalised()
    {
        var file = BuildOne(Src("a", pack: Quantity.Of(500.0000m, Unit.Gram), packStatus: ShopHintStatus.Reviewed, tr: Tr(Language.Bg, "Х", TranslationStatus.Source)));

        file.Products.Single().Pack!.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("500");
    }

    // ---------------------------------------------------------------- Serialize

    private static ShopHintFile Sample() => ShopHintTransfer.Build(
    [
        Src("en:b", pack: Quantity.Of(1.5m, Unit.Litre), packStatus: ShopHintStatus.Reviewed,
            tr: [Tr(Language.Fi, "Maito", term: "maito", termStatus: ShopHintStatus.Reviewed), Tr(Language.Bg, "мляко <&> \"x\"", TranslationStatus.Source, "мляко", ShopHintStatus.Reviewed), Tr(Language.En, "milk", term: "milk", termStatus: ShopHintStatus.Reviewed)]),
        Src("en:a", true, tr: Tr(Language.En, "Apple")),
    ], Now);

    [Fact]
    public void Serialize_HasNoBom_UsesLf_EndsWithNewline()
    {
        var bytes = ShopHintTransfer.Serialize(Sample());

        bytes.Take(3).ShouldNotBe([0xEF, 0xBB, 0xBF]);
        var text = Encoding.UTF8.GetString(bytes);
        text.ShouldNotContain("\r");
        text.ShouldEndWith("\n");
        text.ShouldNotEndWith("\n\n");
    }

    [Fact]
    public void Serialize_SortsLanguageKeys_AndDoesNotEscapeCyrillic()
    {
        var text = Encoding.UTF8.GetString(ShopHintTransfer.Serialize(Sample()));

        text.ShouldContain("мляко");
        text.ShouldNotContain("\\u04");
        var bg = text.IndexOf("\"bg\"", StringComparison.Ordinal);
        var en = text.IndexOf("\"en\"", bg, StringComparison.Ordinal);
        var fi = text.IndexOf("\"fi\"", en, StringComparison.Ordinal);
        (bg >= 0 && en > bg && fi > en).ShouldBeTrue();
    }

    [Fact]
    public void RoundTrip_IsStable()
    {
        var first = ShopHintTransfer.Serialize(Sample());
        var back = ShopHintTransfer.Deserialize(first);
        var second = ShopHintTransfer.Serialize(back);

        second.ShouldBe(first);
        back.Products.Select(p => p.ExternalId).ShouldBe(["en:a", "en:b"]);
        back.Products[1].Pack.ShouldBe(new ShopHintPack(1.5m, "Litre"));
        back.Products[1].Names!["bg"].ShouldBe("мляко <&> \"x\"");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Deserialize_WrongFormatVersion_Throws(int version)
    {
        var json = $$$"""{"header":{"formatVersion":{{{version}}},"exportedAtUtc":"2026-12-05T00:00:00Z","note":"n","counts":{"products":0,"names":0,"terms":0,"packs":0}},"products":[]}""";

        Should.Throw<InvalidDataException>(() => ShopHintTransfer.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    // ---------------------------------------------------------------- Apply

    private static Product Prod(params ProductTranslation[] rows)
    {
        var p = new Product { Id = Guid.NewGuid(), ExternalId = "x" };
        foreach (var r in rows)
        {
            r.ProductId = p.Id;
            p.Translations.Add(r);
        }

        return p;
    }

    private static ProductTranslation Row(Language lang, string name, TranslationStatus status, string[]? syn = null) =>
        new() { Lang = lang, Name = name, Status = status, Synonyms = syn?.ToList() ?? [], UpdatedAt = DateTime.UnixEpoch };

    private static ShopHintProduct Entry(
        (string, string)[]? names = null, (string, string)[]? terms = null, ShopHintPack? pack = null) =>
        new("x",
            names is null ? null : new SortedDictionary<string, string>(names.ToDictionary(n => n.Item1, n => n.Item2)),
            terms is null ? null : new SortedDictionary<string, string>(terms.ToDictionary(n => n.Item1, n => n.Item2)),
            pack);

    [Fact]
    public void Apply_DifferingName_IsOverwritten_KeepingSynonyms_AndBecomesReviewed()
    {
        var p = Prod(Row(Language.En, "old", TranslationStatus.Draft, ["syn1", "syn2"]));

        var r = ShopHintTransfer.Apply(p, Entry(names: [("en", "new")]), Now);

        var row = p.Translations.Single();
        row.Name.ShouldBe("new");
        row.Status.ShouldBe(TranslationStatus.Reviewed);
        row.Synonyms.ShouldBe(["syn1", "syn2"]);
        row.UpdatedAt.ShouldBe(Now);
        r.Names.ShouldBe(1);
    }

    [Fact]
    public void Apply_SourceStaysSource_WhenNameDiffers()
    {
        var p = Prod(Row(Language.Bg, "старо", TranslationStatus.Source));

        ShopHintTransfer.Apply(p, Entry(names: [("bg", "ново")]), Now);

        p.Translations.Single().Status.ShouldBe(TranslationStatus.Source);
        p.Translations.Single().Name.ShouldBe("ново");
    }

    [Fact]
    public void Apply_SameNameSource_IsNoChange()
    {
        var p = Prod(Row(Language.Bg, "същото", TranslationStatus.Source));

        ShopHintTransfer.Apply(p, Entry(names: [("bg", "същото")]), Now).Changed.ShouldBeFalse();
    }

    [Theory]
    [InlineData(TranslationStatus.Draft)]
    [InlineData(TranslationStatus.Machine)]
    public void Apply_SameNameDraftOrMachine_BecomesReviewed(TranslationStatus status)
    {
        var p = Prod(Row(Language.Fi, "maito", status));

        var r = ShopHintTransfer.Apply(p, Entry(names: [("fi", "maito")]), Now);

        p.Translations.Single().Status.ShouldBe(TranslationStatus.Reviewed);
        r.Names.ShouldBe(1);
    }

    [Fact]
    public void Apply_MissingRow_IsCreatedReviewedWithEmptySynonyms()
    {
        var p = Prod();

        var r = ShopHintTransfer.Apply(p, Entry(names: [("fi", "maito")]), Now);

        var row = p.Translations.Single();
        row.Lang.ShouldBe(Language.Fi);
        row.Name.ShouldBe("maito");
        row.Status.ShouldBe(TranslationStatus.Reviewed);
        row.Synonyms.ShouldBeEmpty();
        row.ProductId.ShouldBe(p.Id);
        r.Names.ShouldBe(1);
    }

    [Fact]
    public void Apply_Term_BecomesReviewed_AndDraftTermNotInFileStaysDraft()
    {
        var fi = Row(Language.Fi, "maito", TranslationStatus.Reviewed);
        fi.ShopSearchTerm = "old";
        fi.ShopSearchTermStatus = ShopHintStatus.Draft;
        var en = Row(Language.En, "milk", TranslationStatus.Reviewed);
        en.ShopSearchTerm = "milk draft";
        en.ShopSearchTermStatus = ShopHintStatus.Draft;
        var p = Prod(fi, en);

        var r = ShopHintTransfer.Apply(p, Entry(terms: [("fi", "maito")]), Now);

        fi.ShopSearchTerm.ShouldBe("maito");
        fi.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Reviewed);
        en.ShopSearchTerm.ShouldBe("milk draft");
        en.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
        r.Terms.ShouldBe(1);
    }

    [Fact]
    public void Apply_TermForLanguageWithoutRow_IsSkipped()
    {
        var p = Prod(Row(Language.En, "milk", TranslationStatus.Reviewed));

        var r = ShopHintTransfer.Apply(p, Entry(terms: [("fi", "maito")]), Now);

        p.Translations.Count.ShouldBe(1);
        r.Changed.ShouldBeFalse();
    }

    [Fact]
    public void Apply_Pack_BecomesReviewed()
    {
        var p = Prod();
        p.TypicalPack = Quantity.Of(1m, Unit.Litre);
        p.TypicalPackStatus = ShopHintStatus.Draft;

        var r = ShopHintTransfer.Apply(p, Entry(pack: new ShopHintPack(2m, "Litre")), Now);

        p.TypicalPack.ShouldBe(Quantity.Of(2m, Unit.Litre));
        p.TypicalPackStatus.ShouldBe(ShopHintStatus.Reviewed);
        r.Packs.ShouldBe(1);
    }

    [Fact]
    public void Apply_NoPackInEntry_LeavesDraftPackUntouched()
    {
        var p = Prod();
        p.TypicalPack = Quantity.Of(1m, Unit.Litre);
        p.TypicalPackStatus = ShopHintStatus.Draft;

        ShopHintTransfer.Apply(p, Entry(names: [("en", "x")]), Now);

        p.TypicalPackStatus.ShouldBe(ShopHintStatus.Draft);
    }

    [Fact]
    public void Apply_SecondTime_ChangesNothing()
    {
        var p = Prod(Row(Language.Bg, "а", TranslationStatus.Source), Row(Language.Fi, "x", TranslationStatus.Draft));
        var entry = Entry(
            names: [("bg", "б"), ("en", "new"), ("fi", "maito")],
            terms: [("bg", "б"), ("fi", "maito")],
            pack: new ShopHintPack(500m, "Gram"));

        var first = ShopHintTransfer.Apply(p, entry, Now);
        var second = ShopHintTransfer.Apply(p, entry, Now.AddHours(1));

        first.Changed.ShouldBeTrue();
        second.Changed.ShouldBeFalse();
        p.Translations.Count.ShouldBe(3);
    }

    [Fact]
    public void Apply_UnknownLanguageCodeAndUnit_AreIgnored()
    {
        var p = Prod(Row(Language.En, "milk", TranslationStatus.Reviewed));

        var r = ShopHintTransfer.Apply(p, Entry(names: [("xx", "n")], terms: [("zz", "t")], pack: new ShopHintPack(1m, "Bucket")), Now);

        r.Changed.ShouldBeFalse();
        p.Translations.Count.ShouldBe(1);
        p.TypicalPack.ShouldBeNull();
        p.TypicalPackStatus.ShouldBeNull();
    }

    // ---------------------------------------------------------------- committed data file

    [Fact]
    public void CommittedShopHintsFile_Deserializes_AndHeaderCountsMatch()
    {
        var path = Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "shop-hints.json");
        File.Exists(path).ShouldBeTrue(path);

        var file = ShopHintTransfer.Deserialize(File.ReadAllBytes(path));

        file.Header.FormatVersion.ShouldBe(1);
        file.Header.Counts.Products.ShouldBe(file.Products.Count);
        file.Header.Counts.Names.ShouldBe(file.Products.Sum(p => p.Names?.Count ?? 0));
        file.Header.Counts.Terms.ShouldBe(file.Products.Sum(p => p.Terms?.Count ?? 0));
        file.Header.Counts.Packs.ShouldBe(file.Products.Count(p => p.Pack is not null));
        file.Products.Select(p => p.ExternalId).Distinct(StringComparer.Ordinal).Count().ShouldBe(file.Products.Count);
        file.Products.Select(p => p.ExternalId).ShouldBe(file.Products.Select(p => p.ExternalId).OrderBy(x => x, StringComparer.Ordinal));
        file.Products.ShouldAllBe(p => !string.IsNullOrWhiteSpace(p.ExternalId));
    }

    [Fact]
    public void ImportSummary_PrintsCounts_AndCapsUnknownIdsAtTwenty()
    {
        var s = new ShopHintImportSummary { Matched = 3, Unknown = 25 };
        for (var i = 0; i < 25; i++)
        {
            s.UnknownIds.Add("id" + i);
        }

        var w = new StringWriter();
        s.Print(w, dryRun: true);

        var text = w.ToString();
        text.ShouldContain("dry run");
        text.ShouldContain("matched 3");
        text.ShouldContain("id19");
        text.ShouldNotContain("id20");
        text.ShouldContain("and 5 more");
    }
}
