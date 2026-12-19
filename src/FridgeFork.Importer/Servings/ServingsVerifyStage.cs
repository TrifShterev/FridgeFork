using System.Globalization;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Importer.Servings;

internal sealed class ServingsVerifySummary
{
    public int Candidates;
    public int AlreadyAnswered;
    public int ExplicitHits;
    public int Sent;
    public int Answered;
    public int Pending;
    public bool Stopped;
    public Dictionary<string, int> Failures { get; } = new(StringComparer.Ordinal);

    public int Failed => Failures.Values.Sum();

    public void Fail(string reason, int n = 1) => Failures[reason] = Failures.GetValueOrDefault(reason) + n;
}

/// <summary>
/// <c>verify-servings</c>: the independent second opinion on AI-estimated servings (nutrition plan section 5.6). Per recipe: first the explicit
/// yield in the original text (deterministic, no AI), then <see cref="IRecipeServingsVerifier"/> (sync, or the provider batch API with
/// <c>--batch</c>). It only <b>stores answers</b> under <c>.local/importer/servings/</c>; <c>apply-servings</c> writes them. Resumable: an answered
/// recipe is never asked again, a failed one is retried by the next run, and an open batch is polled with its identical request.
/// </summary>
internal sealed class ServingsVerifyStage(
    ServingsStaging staging, IRecipeServingsVerifier? verifier, INutritionInputReader reader, ImporterSettings settings, TextWriter log)
{
    public const int SyncPage = 200;
    private const int EstimatedInputTokens = 250;
    private const int EstimatedOutputTokens = 40;

    public async Task<ServingsVerifySummary> RunAsync(FridgeForkDbContext db, string scope, bool batch, bool dryRun, int? limit, CancellationToken ct)
    {
        var summary = new ServingsVerifySummary();
        try
        {
            if (!dryRun && batch && staging.LoadBatches().Open.Count > 0)
            {
                // Poll first; never mix new submissions into a run that still has open batches.
                await ResolveOpenBatchesAsync(summary, ct);
                return summary;
            }

            var (candidates, counts) = await ServingsCandidates.LoadAsync(db, settings, scope, log, ct);
            var answers = staging.Answers.LoadAll();
            summary.Candidates = candidates.Count;
            var pending = candidates.Where(c => !answers.ContainsKey(c.Key)).ToList();
            summary.AlreadyAnswered = candidates.Count - pending.Count;
            if (limit is { } n)
            {
                pending = pending.Take(n).ToList();
            }

            var explicitHits = pending.Where(c => c.Explicit is not null).ToList();
            var toAsk = pending.Where(c => c.Explicit is null).ToList();
            summary.ExplicitHits = explicitHits.Count;
            summary.Sent = toAsk.Count;

            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"Servings scope '{scope}': kaggle {counts.Kaggle:N0} (no CSV row: {counts.KaggleNoCsvRow:N0}), gotvach outside 1-{ServingsCandidates.MaxSourcePortions} portions {counts.GotvachDefault:N0} (no source row or text: {counts.GotvachNoSourceRow:N0}); {summary.AlreadyAnswered:N0} already answered; this run: {explicitHits.Count:N0} explicit yields (no AI), {toAsk.Count:N0} for the model."));

            if (dryRun)
            {
                var calls = (int)Math.Ceiling(toAsk.Count / (double)RecipeServingsLimits.ChunkSize);
                var batches = (int)Math.Ceiling(toAsk.Count / (double)RecipeServingsLimits.MaxRecipesPerBatch);
                await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"Dry run: nothing written, no AI call. Estimate for the model: {calls:N0} calls of up to {RecipeServingsLimits.ChunkSize} recipes in {batches:N0} provider batch(es), about {(long)toAsk.Count * EstimatedInputTokens:N0} input and {(long)toAsk.Count * EstimatedOutputTokens:N0} output tokens."));
                return summary;
            }

            if (explicitHits.Count > 0)
            {
                staging.Answers.Append(explicitHits.Select(c => new ServingsAnswer(
                    c.Key, c.Explicit!.Servings, RecipeServingsVocabulary.Explicit, RecipeServingsVocabulary.High,
                    Cut("matched: " + c.Explicit.Matched), ServingsAnswer.OriginText, c.Scope, c.Current, c.Title)));
                summary.Answered += explicitHits.Count;
            }

            if (toAsk.Count == 0)
            {
                return summary;
            }

            if (verifier is null)
            {
                throw new InvalidOperationException("The servings verifier is not available.");
            }

            var hints = await ServingsCandidates.HintsAsync(reader, toAsk.Select(c => c.RecipeId).ToList(), ct);
            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Nutrition hints (kcal and mass) for {hints.Count:N0} of {toAsk.Count:N0} recipes."));
            var staged = toAsk.Select(c =>
            {
                var hint = hints.TryGetValue(c.RecipeId, out var h) ? h : ((int Kcal, int Grams)?)null;
                return new ServingsStagedInput(
                    new RecipeServingsInput(c.Key, c.Title, c.Course, c.Cuisine, c.IngredientLines, c.Steps, hint?.Kcal, hint?.Grams),
                    c.Current, c.Scope, c.Title);
            }).ToList();
            staging.Inputs.Append(staged);

            if (batch)
            {
                foreach (var chunk in staged.Chunk(RecipeServingsLimits.MaxRecipesPerBatch))
                {
                    var ticket = await verifier.SubmitAsync(new RecipeServingsBatchRequest(chunk.Select(s => s.Input).ToList()), ct);
                    foreach (var rejected in ticket.Rejected)
                    {
                        summary.Fail(rejected.Reason.ToString());
                    }

                    if (ticket.BatchId is null)
                    {
                        continue;
                    }

                    var file = staging.LoadBatches();
                    file.Open.Add(new ServingsBatchState(ticket.BatchId, chunk.Select(s => s.Input.Key).ToList(), DateTimeOffset.UtcNow));
                    staging.SaveBatches(file);
                    await log.WriteLineAsync($"Submitted batch {ticket.BatchId} ({chunk.Length:N0} recipes).");
                }

                await ResolveOpenBatchesAsync(summary, ct);
            }
            else
            {
                foreach (var page in staged.Chunk(SyncPage))
                {
                    var result = await verifier.VerifyAsync(page.Select(s => s.Input).ToList(), ct);
                    Store(result, page.ToDictionary(s => s.Input.Key, StringComparer.Ordinal), summary);
                    await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  stored page: {summary.Answered:N0} answers so far."));
                }
            }
        }
        catch (AiBudgetExceededException ex)
        {
            summary.Stopped = true;
            await log.WriteLineAsync($"AI budget exceeded; stopping. Re-run to resume: {ex.Message}");
        }
        catch (AiClientException ex)
        {
            summary.Stopped = true;
            await log.WriteLineAsync($"The AI provider failed; stopping. Answers so far are kept; re-run to resume: {ex.Message}");
        }

        return summary;
    }

    private async Task ResolveOpenBatchesAsync(ServingsVerifySummary summary, CancellationToken ct)
    {
        var file = staging.LoadBatches();
        if (file.Open.Count == 0 || verifier is null)
        {
            return;
        }

        var inputs = staging.Inputs.LoadAll();
        foreach (var state in file.Open.ToList())
        {
            var requests = state.Keys.Select(k => inputs.GetValueOrDefault(k)).ToList();
            if (requests.Any(r => r is null))
            {
                await log.WriteLineAsync($"Batch {state.BatchId}: the staged inputs are incomplete; dropping it (run again to resubmit).");
                await TryDeleteAsync(state.BatchId, ct);
                file.Open.Remove(state);
                staging.SaveBatches(file);
                continue;
            }

            var poll = await verifier.PollAsync(state.BatchId, new RecipeServingsBatchRequest(requests.Select(r => r!.Input).ToList()), ct);
            switch (poll.Status.State)
            {
                case AiBatchState.Pending:
                    summary.Pending += state.Keys.Count;
                    await log.WriteLineAsync($"Batch {state.BatchId} is still pending ({poll.Status.Completed}/{poll.Status.Total}). Re-run later.");
                    break;
                case AiBatchState.Completed when poll.Result is { } result:
                    Store(result, state.Keys.ToDictionary(k => k, k => inputs[k], StringComparer.Ordinal), summary);
                    await TryDeleteAsync(state.BatchId, ct);
                    file.Open.Remove(state);
                    staging.SaveBatches(file);
                    break;
                default:
                    await log.WriteLineAsync($"Batch {state.BatchId} ended {poll.Status.State}; dropped. Run again to resubmit.");
                    await TryDeleteAsync(state.BatchId, ct);
                    summary.Fail("Batch" + poll.Status.State);
                    file.Open.Remove(state);
                    staging.SaveBatches(file);
                    break;
            }
        }
    }

    private void Store(AiBatchResult<RecipeServingsVerdict> result, Dictionary<string, ServingsStagedInput> staged, ServingsVerifySummary summary)
    {
        foreach (var failure in result.Failures)
        {
            summary.Fail(failure.Reason.ToString());
        }

        var answers = new List<ServingsAnswer>();
        foreach (var verdict in result.Items)
        {
            if (!staged.TryGetValue(verdict.Key, out var input))
            {
                continue;
            }

            answers.Add(new ServingsAnswer(
                verdict.Key, verdict.Servings, verdict.Evidence, verdict.Confidence, Cut(verdict.Reason),
                ServingsAnswer.OriginAi, input.Scope, input.Current, input.Title));
        }

        staging.Answers.Append(answers);
        summary.Answered += answers.Count;
    }

    private async Task TryDeleteAsync(string batchId, CancellationToken ct)
    {
        try
        {
            await verifier!.DeleteBatchAsync(batchId, ct);
        }
        catch (AiClientException ex)
        {
            await log.WriteLineAsync($"Could not delete batch {batchId} at the provider: {ex.Message}");
        }
    }

    private static string Cut(string text) => text.Length <= RecipeServingsLimits.MaxReasonLength ? text : text[..RecipeServingsLimits.MaxReasonLength];

    public static void Print(ServingsVerifySummary s, bool dryRun, TextWriter w)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Servings verification{(dryRun ? " (dry run)" : string.Empty)}: in scope {s.Candidates:N0}, already answered {s.AlreadyAnswered:N0}, explicit yields {s.ExplicitHits:N0}, for the model {s.Sent:N0}, answers stored {s.Answered:N0}, pending {s.Pending:N0}, failed {s.Failed:N0}{(s.Stopped ? ", STOPPED" : string.Empty)}."));
        foreach (var (reason, n) in s.Failures.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WriteLine($"  failure {reason}: {n:N0}");
        }

        if (s.Failed > 0)
        {
            w.WriteLine("Failed recipes keep their value and are retried by the next run.");
        }
    }
}
