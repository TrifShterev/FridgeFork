using System.Text;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

public sealed class StagingStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private JsonlStore<ClassifiedRecipe> Store() => new(_dir.File("classified.jsonl"), r => r.Key);

    private static ClassifiedRecipe Rec(string key, string course = "Main") => new(key, course, "Italian", "Easy");

    [Fact]
    public void LoadAll_OfAMissingFile_IsEmpty()
    {
        Store().LoadAll().ShouldBeEmpty();
    }

    [Fact]
    public void Append_ThenLoadAll_ResumesWhatWasWritten_AcrossInstances()
    {
        Store().Append([Rec("a"), Rec("b")]);
        Store().Append([Rec("c")]);

        Store().LoadAll().Keys.ShouldBe(["a", "b", "c"], ignoreOrder: true);
    }

    [Fact]
    public void LoadAll_LastLineForAKeyWins()
    {
        Store().Append([Rec("a", "Main")]);
        Store().Append([Rec("a", "Dessert")]);

        Store().LoadAll()["a"].Course.ShouldBe("Dessert");
    }

    [Fact]
    public void LoadAll_IgnoresAHalfWrittenLastLine()
    {
        Store().Append([Rec("a"), Rec("b")]);
        File.AppendAllText(_dir.File("classified.jsonl"), "{\"key\":\"c\",\"course\":\"Ma", new UTF8Encoding(false));

        var all = Store().LoadAll();

        all.Keys.ShouldBe(["a", "b"], ignoreOrder: true);
    }

    [Fact]
    public void LoadAll_SkipsBlankLines()
    {
        Store().Append([Rec("a")]);
        File.AppendAllText(_dir.File("classified.jsonl"), "\n\n   \n");
        Store().Append([Rec("b")]);

        Store().LoadAll().Count.ShouldBe(2);
    }

    [Fact]
    public void Append_AfterACrashLeftAHalfWrittenLine_DoesNotLoseTheNextRecord()
    {
        Store().Append([Rec("a")]);
        File.AppendAllText(_dir.File("classified.jsonl"), "{\"key\":\"x\",\"course\":\"Ma", new UTF8Encoding(false)); // no trailing newline

        Store().Append([Rec("b"), Rec("c")]);

        Store().LoadAll().Keys.ShouldBe(["a", "b", "c"], ignoreOrder: true);
    }

    [Fact]
    public void Append_KeepsCyrillicAndQuotesReadable()
    {
        var store = new JsonlStore<TranslatedRecipeRecord>(_dir.File("tr.jsonl"), r => r.Key);
        store.Append([new TranslatedRecipeRecord("1", "en", "Супа \"топчета\"", null, [], ["Стъпка едно."], "h")]);

        File.ReadAllText(_dir.File("tr.jsonl")).ShouldContain("Супа");
        store.LoadAll()["1"].Title.ShouldBe("Супа \"топчета\"");
    }

    [Fact]
    public void TranslatedRecipeRecord_RoundTripsItsSourceHash()
    {
        var store = new JsonlStore<TranslatedRecipeRecord>(_dir.File("tr.jsonl"), r => r.Key);
        store.Append([new TranslatedRecipeRecord("1", "en", "Soup", null, [], ["Step."], "abc123")]);

        store.LoadAll()["1"].SourceHash.ShouldBe("abc123");
    }

    [Fact]
    public void OldTranslationJson_WithoutASourceHash_LoadsWithNull()
    {
        File.WriteAllText(
            _dir.File("tr.jsonl"),
            "{\"key\":\"1\",\"lang\":\"en\",\"title\":\"Soup\",\"description\":null,\"notes\":[],\"steps\":[\"Step.\"]}\n",
            new UTF8Encoding(false));
        var store = new JsonlStore<TranslatedRecipeRecord>(_dir.File("tr.jsonl"), r => r.Key);

        var loaded = store.LoadAll().ShouldHaveSingleItem().Value;

        loaded.Title.ShouldBe("Soup");
        loaded.SourceHash.ShouldBeNull();
    }

    [Fact]
    public void FailuresOfTheDroppedRewriteStage_AreIgnoredOnLoad()
    {
        File.WriteAllLines(
            _dir.File("failures.jsonl"),
            [
                "{\"stage\":\"rewrite\",\"unit\":\"1\",\"reason\":\"Truncated\",\"detail\":\"x\",\"attempts\":2,\"permanent\":false}",
                "{\"stage\":\"translate-recipes\",\"unit\":\"2|en\",\"reason\":\"Truncated\",\"detail\":\"x\",\"attempts\":1,\"permanent\":false}",
            ],
            new UTF8Encoding(false));

        var store = Failures();

        store.Get("rewrite", "1").ShouldBeNull();
        store.All.ShouldHaveSingleItem().Unit.ShouldBe("2|en");
        store.Attempts("translate-recipes", "2|en").ShouldBe(1);
    }

    // ---------------------------------------------------------------- FailureStore

    private FailureStore Failures() => new(_dir.File("failures.jsonl"));

    [Fact]
    public void FailureStore_CountsAttempts_AndPersistsThemAcrossRuns()
    {
        var store = Failures();
        store.RecordFailure("translate-recipes", "1", "Truncated", "x", permanent: false);
        store.RecordFailure("translate-recipes", "1", "Truncated", "x", permanent: false);
        store.Save();

        var reloaded = Failures();

        reloaded.Attempts("translate-recipes", "1").ShouldBe(2);
        reloaded.IsExhausted("translate-recipes", "1").ShouldBeFalse();
        reloaded.RecordFailure("translate-recipes", "1", "Truncated", "x", permanent: false);
        reloaded.IsExhausted("translate-recipes", "1").ShouldBeTrue();
    }

    [Fact]
    public void FailureStore_PermanentIsExhaustedAtOnce()
    {
        var store = Failures();
        store.RecordFailure("translate-recipes", "1", "InputRejected", "x", permanent: true);

        store.IsPermanent("translate-recipes", "1").ShouldBeTrue();
        store.IsExhausted("translate-recipes", "1").ShouldBeTrue();
    }

    [Fact]
    public void FailureStore_ResetRetryable_KeepsPermanentAndOtherStages()
    {
        var store = Failures();
        store.RecordFailure("translate-recipes", "1", "Truncated", "x", permanent: false);
        store.RecordFailure("translate-recipes", "2", "InputRejected", "x", permanent: true);
        store.RecordFailure("classify-recipes", "3|en", "Truncated", "x", permanent: false);

        store.ResetRetryable("translate-recipes").ShouldBe(1);

        store.Attempts("translate-recipes", "1").ShouldBe(0);
        store.IsPermanent("translate-recipes", "2").ShouldBeTrue();
        store.Attempts("classify-recipes", "3|en").ShouldBe(1);
    }

    [Fact]
    public void FailureStore_ShortensLongDetails()
    {
        var store = Failures();
        store.RecordFailure("translate-recipes", "1", "InvalidOutput", new string('x', 5000), permanent: false);

        store.Get("translate-recipes", "1")!.Detail.Length.ShouldBeLessThanOrEqualTo(300);
    }

    // ---------------------------------------------------------------- Staging

    [Fact]
    public void Staging_SelectionRoundTrips_AndIsNullWhenAbsent()
    {
        var staging = new Staging(_dir.File("stage"));
        staging.LoadSelection().ShouldBeNull();

        staging.SaveSelection(new SelectionFile(2, ["5", "9"]));

        var loaded = staging.LoadSelection()!;
        loaded.Count.ShouldBe(2);
        loaded.Keys.ShouldBe(["5", "9"]);
    }
}
