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

    [Fact(Skip = "defect (domain-data): JsonlStore.Append writes straight after a half-written last line (no newline), so the next record is glued onto it and silently dropped by LoadAll. Fix: start Append with a newline when the file does not end with one.")]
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
        var store = new JsonlStore<RewrittenRecord>(_dir.File("rw.jsonl"), r => r.Key);
        store.Append([new RewrittenRecord("1", "h", "Супа \"топчета\"", null, ["Стъпка едно."])]);

        File.ReadAllText(_dir.File("rw.jsonl")).ShouldContain("Супа");
        store.LoadAll()["1"].Title.ShouldBe("Супа \"топчета\"");
    }

    // ---------------------------------------------------------------- FailureStore

    private FailureStore Failures() => new(_dir.File("failures.jsonl"));

    [Fact]
    public void FailureStore_CountsAttempts_AndPersistsThemAcrossRuns()
    {
        var store = Failures();
        store.RecordFailure("rewrite", "1", "Truncated", "x", permanent: false);
        store.RecordFailure("rewrite", "1", "Truncated", "x", permanent: false);
        store.Save();

        var reloaded = Failures();

        reloaded.Attempts("rewrite", "1").ShouldBe(2);
        reloaded.IsExhausted("rewrite", "1").ShouldBeFalse();
        reloaded.RecordFailure("rewrite", "1", "Truncated", "x", permanent: false);
        reloaded.IsExhausted("rewrite", "1").ShouldBeTrue();
    }

    [Fact]
    public void FailureStore_PermanentIsExhaustedAtOnce()
    {
        var store = Failures();
        store.RecordFailure("rewrite", "1", "InputRejected", "x", permanent: true);

        store.IsPermanent("rewrite", "1").ShouldBeTrue();
        store.IsExhausted("rewrite", "1").ShouldBeTrue();
    }

    [Fact]
    public void FailureStore_ResetRetryable_KeepsPermanentAndOtherStages()
    {
        var store = Failures();
        store.RecordFailure("rewrite", "1", "Truncated", "x", permanent: false);
        store.RecordFailure("rewrite", "2", "InputRejected", "x", permanent: true);
        store.RecordFailure("translate-recipes", "3|en", "Truncated", "x", permanent: false);

        store.ResetRetryable("rewrite").ShouldBe(1);

        store.Attempts("rewrite", "1").ShouldBe(0);
        store.IsPermanent("rewrite", "2").ShouldBeTrue();
        store.Attempts("translate-recipes", "3|en").ShouldBe(1);
    }

    [Fact]
    public void FailureStore_ShortensLongDetails()
    {
        var store = Failures();
        store.RecordFailure("rewrite", "1", "InvalidOutput", new string('x', 5000), permanent: false);

        store.Get("rewrite", "1")!.Detail.Length.ShouldBeLessThanOrEqualTo(300);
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
