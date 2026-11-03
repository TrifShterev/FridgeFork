using FluentValidation;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

public sealed class AiStageRunnerTests : IDisposable
{
    private const string Stage = "translate-recipes";

    private readonly TempDirectory _dir = new();
    private readonly StringWriter _log = new();

    public void Dispose() => _dir.Dispose();

    private FailureStore Failures() => new(_dir.File("failures.jsonl"));

    private static AiUsage Usage => new(1, 10, 10);

    private static AiItemFailure Fail(string key, AiFailureReason reason) => new(key, null, reason, "scripted");

    private static BatchOutcome Ok(params string[] keys) => new(keys.ToHashSet(), [], Usage);

    private static BatchOutcome Failed(AiFailureReason reason, params string[] keys) =>
        new(new HashSet<string>(), keys.Select(k => Fail(k, reason)).ToList(), Usage);

    private Task<StageResult> RunAsync(
        IReadOnlyList<string> todo,
        FailureStore failures,
        Func<IReadOnlyList<string>, int, Task<BatchOutcome>> script,
        string? language = null,
        int batchSize = 100)
    {
        var calls = 0;
        return AiStageRunner.RunAsync(
            Stage,
            language,
            todo,
            k => k,
            pending => pending.Chunk(batchSize).Select(c => (IReadOnlyList<string>)c).ToList(),
            (batch, _) => script(batch, ++calls),
            failures,
            _log,
            CancellationToken.None);
    }

    [Fact]
    public async Task AllSucceed_NothingIsRecorded()
    {
        var failures = Failures();

        var result = await RunAsync(["a", "b"], failures, (b, _) => Task.FromResult(Ok([.. b])));

        result.Succeeded.ShouldBe(2);
        result.Rejected.ShouldBe(0);
        result.Exhausted.ShouldBe(0);
        result.Stopped.ShouldBeFalse();
        result.Usage.Calls.ShouldBe(1);
        failures.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task InputRejected_IsPermanent_AndNeverRetried()
    {
        var failures = Failures();
        var calls = 0;

        var result = await RunAsync(["a"], failures, (_, _) =>
        {
            calls++;
            return Task.FromResult(Failed(AiFailureReason.InputRejected, "a"));
        });

        calls.ShouldBe(1);
        result.Rejected.ShouldBe(1);
        result.Exhausted.ShouldBe(0);
        failures.IsPermanent(Stage, "a").ShouldBeTrue();

        // A later run does not even send it.
        var again = await RunAsync(["a"], Failures(), (_, _) =>
        {
            calls++;
            return Task.FromResult(Ok("a"));
        });
        calls.ShouldBe(1);
        again.Rejected.ShouldBe(1);
    }

    [Theory]
    [InlineData(AiFailureReason.Truncated)]
    [InlineData(AiFailureReason.Blocked)]
    [InlineData(AiFailureReason.Unparseable)]
    [InlineData(AiFailureReason.MissingFromOutput)]
    [InlineData(AiFailureReason.DuplicateInOutput)]
    [InlineData(AiFailureReason.InvalidOutput)]
    public async Task RetryableReasons_StopAfterThreeAttempts(AiFailureReason reason)
    {
        var failures = Failures();
        var calls = 0;

        var result = await RunAsync(["a"], failures, (_, _) =>
        {
            calls++;
            return Task.FromResult(Failed(reason, "a"));
        });

        calls.ShouldBe(AiStageRunner.MaxAttempts);
        failures.Attempts(Stage, "a").ShouldBe(3);
        failures.IsPermanent(Stage, "a").ShouldBeFalse();
        result.Exhausted.ShouldBe(1);
        result.Rejected.ShouldBe(0);
    }

    [Fact]
    public async Task AttemptsAreCountedAcrossRuns()
    {
        var seeded = Failures();
        seeded.RecordFailure(Stage, "a", "Truncated", "x", permanent: false);
        seeded.RecordFailure(Stage, "a", "Truncated", "x", permanent: false);
        seeded.Save();
        var calls = 0;

        var result = await RunAsync(["a"], Failures(), (_, _) =>
        {
            calls++;
            return Task.FromResult(Failed(AiFailureReason.Truncated, "a"));
        });

        calls.ShouldBe(1);
        result.Exhausted.ShouldBe(1);
        Failures().Attempts(Stage, "a").ShouldBe(3);
    }

    [Fact]
    public async Task ARetryThatSucceeds_ClearsTheFailureRecord()
    {
        var failures = Failures();

        var result = await RunAsync(["a"], failures, (b, n) =>
            Task.FromResult(n == 1 ? Failed(AiFailureReason.Unparseable, "a") : Ok([.. b])));

        result.Succeeded.ShouldBe(1);
        failures.Get(Stage, "a").ShouldBeNull();
    }

    [Fact]
    public async Task OnlyTheFailedItemsAreRetried_InFreshBatches()
    {
        var failures = Failures();
        var batches = new List<string[]>();

        await RunAsync(["a", "b", "c"], failures, (b, n) =>
        {
            batches.Add([.. b]);
            return Task.FromResult(n == 1 ? new BatchOutcome(new HashSet<string> { "a", "c" }, [Fail("b", AiFailureReason.InvalidOutput)], Usage) : Ok([.. b]));
        });

        batches.Count.ShouldBe(2);
        batches[1].ShouldBe(["b"]);
    }

    [Fact]
    public async Task AnItemMissingFromBothOkAndFailures_CountsAsMissingFromOutput()
    {
        var failures = Failures();

        await RunAsync(["a"], failures, (_, _) => Task.FromResult(new BatchOutcome(new HashSet<string>(), [], Usage)));

        failures.Get(Stage, "a")!.Reason.ShouldBe(nameof(AiFailureReason.MissingFromOutput));
    }

    [Fact]
    public async Task BudgetExceeded_StopsCleanly_AndKeepsEarlierBatches()
    {
        var failures = Failures();

        var result = await RunAsync(["a", "b"], failures, (b, n) =>
            n == 1 ? Task.FromResult(Ok([.. b])) : throw new AiBudgetExceededException("cap"), batchSize: 1);

        result.Stopped.ShouldBeTrue();
        result.StopReason.ShouldBe("request budget used up");
        result.Succeeded.ShouldBe(1);
        failures.Get(Stage, "b").ShouldBeNull(); // not tried, so not recorded as a failure
        File.Exists(_dir.File("failures.jsonl")).ShouldBeTrue();
    }

    [Fact]
    public async Task AiClientException_StopsCleanly_WithItsMessage()
    {
        var failures = Failures();
        var calls = 0;

        var result = await RunAsync(["a"], failures, (_, _) =>
        {
            calls++;
            throw new AiClientException("quota hit");
        });

        calls.ShouldBe(1);
        result.Stopped.ShouldBeTrue();
        result.StopReason.ShouldBe("quota hit");
        failures.Attempts(Stage, "a").ShouldBe(0);
    }

    [Fact]
    public async Task AStoppedRun_KeepsFailuresRecordedBeforeTheStop()
    {
        var failures = Failures();

        await RunAsync(["a", "b"], failures, (_, n) =>
            n == 1 ? Task.FromResult(Failed(AiFailureReason.Truncated, "a")) : throw new AiClientException("down"), batchSize: 1);

        Failures().Attempts(Stage, "a").ShouldBe(1);
    }

    [Fact]
    public async Task ValidationException_Propagates()
    {
        var failures = Failures();

        await Should.ThrowAsync<ValidationException>(() =>
            RunAsync(["a"], failures, (_, _) => throw new ValidationException("coding bug")));
    }

    [Fact]
    public async Task ResetFailures_GivesRetryableItemsFreshAttempts_ButNotPermanentOnes()
    {
        var exhausted = Failures();
        for (var i = 0; i < 3; i++)
        {
            exhausted.RecordFailure(Stage, "a", "Truncated", "x", permanent: false);
        }

        exhausted.RecordFailure(Stage, "b", "InputRejected", "x", permanent: true);
        exhausted.Save();
        var calls = new List<string>();
        Task<BatchOutcome> Script(IReadOnlyList<string> batch, int n)
        {
            calls.AddRange(batch);
            return Task.FromResult(Ok([.. batch]));
        }

        var before = await RunAsync(["a", "b"], Failures(), Script);
        before.Exhausted.ShouldBe(1);
        before.Rejected.ShouldBe(1);
        calls.ShouldBeEmpty();

        var reset = Failures();
        reset.ResetRetryable(Stage).ShouldBe(1);
        var after = await RunAsync(["a", "b"], reset, Script);

        calls.ShouldBe(["a"]);
        after.Succeeded.ShouldBe(1);
        after.Rejected.ShouldBe(1);
        reset.IsPermanent(Stage, "b").ShouldBeTrue();
    }

    [Fact]
    public async Task WithALanguage_FailuresAreTrackedPerKeyAndLanguage()
    {
        var failures = Failures();

        await RunAsync(["a"], failures, (_, _) => Task.FromResult(Failed(AiFailureReason.InputRejected, "a")), language: "en");

        failures.IsPermanent(Stage, "a|en").ShouldBeTrue();
        failures.IsPermanent(Stage, "a|fi").ShouldBeFalse();
        failures.Get(Stage, "a").ShouldBeNull();
    }
}
