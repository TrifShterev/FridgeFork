using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Input rules for photo picking. A request that breaks one is never sent (and gets no result), and the rest of the
/// batch goes ahead.
/// </summary>
public static class PhotoPickInputRules
{
    /// <summary>
    /// Normalises a request (single-line text, at most <see cref="PhotoPickLimits.MaxCandidates"/> distinct valid
    /// candidates) and checks it. Returns null and sets <paramref name="reason"/> when the request must not be sent.
    /// </summary>
    public static PhotoPickRequest? Prepare(PhotoPickRequest? request, out string? reason)
    {
        if (request is null)
        {
            reason = "The request is missing.";
            return null;
        }

        if (!AiInputRules.IsValidKey(request.RecipeRef))
        {
            reason = "The recipe reference is not a valid key (1-64 characters of A-Z a-z 0-9 _ . : -).";
            return null;
        }

        var title = PlainTextRules.NormalizeLine(request.TitleEn);
        var course = PlainTextRules.NormalizeLine(request.Course);
        reason = PlainTextRules.Check(title, "title", PhotoPickLimits.MaxTitleLength, allowEmpty: false, allowNewLines: false)
            ?? PlainTextRules.Check(course, "course", PhotoPickLimits.MaxCourseLength, allowEmpty: true, allowNewLines: false);
        if (reason is not null)
        {
            return null;
        }

        var candidates = new List<PhotoCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in request.Candidates ?? [])
        {
            if (candidates.Count == PhotoPickLimits.MaxCandidates)
            {
                break;
            }

            if (candidate is null)
            {
                continue;
            }

            var candidateTitle = PlainTextRules.NormalizeLine(candidate.Title);
            var valid = PlainTextRules.Check(candidate.Slug, "slug", PhotoPickLimits.MaxSlugLength, allowEmpty: false, allowNewLines: false) is null
                && candidate.Slug == candidate.Slug.Trim()
                && PlainTextRules.Check(candidateTitle, "candidate title", PhotoPickLimits.MaxCandidateTitleLength, allowEmpty: false, allowNewLines: false) is null;
            if (valid && seen.Add(candidate.Slug))
            {
                candidates.Add(new PhotoCandidate(candidate.Slug, candidateTitle));
            }
        }

        if (candidates.Count == 0)
        {
            reason = "The request has no valid candidate photo.";
            return null;
        }

        reason = null;
        return new PhotoPickRequest(request.RecipeRef, title, course.Length == 0 ? null : course, candidates);
    }
}

/// <summary>The result of <see cref="PhotoPickOutputValidator.Evaluate"/>: <c>Decided</c> are final; <c>Retry</c> are the sent requests that need a follow-up call, with a count of each reason.</summary>
public sealed record PhotoPickEvaluation(
    IReadOnlyList<PhotoPick> Decided,
    IReadOnlyList<PhotoPickRequest> Retry,
    int InvalidSlugCount,
    int MissingCount,
    int DuplicatedCount);

/// <summary>
/// Checks a photo-pick answer against the requests that were sent. Nothing in the answer is trusted:
/// <list type="bullet">
/// <item>an entry for a recipe that was not sent is ignored;</item>
/// <item>a second entry for the same recipe is ignored (the first one wins);</item>
/// <item>a slug that is empty, over-long, contains control characters, or is not one of that recipe's own candidates
/// (an exact, case-sensitive match) becomes "no photo" (<c>Slug = null</c>);</item>
/// <item>a recipe the answer does not mention gets no result at all.</item>
/// </list>
/// </summary>
public static class PhotoPickOutputValidator
{
    public static IReadOnlyList<PhotoPick> Validate(IReadOnlyList<PhotoPickRequest> sent, RecipePhotoOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(output);

        var byRef = new Dictionary<string, PhotoPickRequest>(StringComparer.Ordinal);
        foreach (var request in sent)
        {
            byRef[request.RecipeRef] = request;
        }

        var answered = new HashSet<string>(StringComparer.Ordinal);
        var picks = new List<PhotoPick>();
        foreach (var entry in output.Picks)
        {
            if (entry.RecipeRef is null
                || entry.RecipeRef.Length > TranslationLimits.MaxKeyLength
                || !byRef.TryGetValue(entry.RecipeRef, out var request)
                || !answered.Add(entry.RecipeRef))
            {
                continue;
            }

            picks.Add(new PhotoPick(request.RecipeRef, ResolveSlug(request, entry.Slug)));
        }

        return picks;
    }

    /// <summary>
    /// Sorts a primary answer into the recipes that are decided and the recipes that need a follow-up on the fallback model.
    /// <list type="bullet">
    /// <item>decided: the slug is one of the recipe's own candidates, or it is exactly empty (a real "none fits" decision,
    /// which is never retried);</item>
    /// <item>to retry: the slug is not in the recipe's candidates, is malformed (whitespace, control characters, over-long),
    /// the recipe has more than one entry, or the answer has no entry for it;</item>
    /// <item>an entry for a recipe that was not sent is ignored.</item>
    /// </list>
    /// </summary>
    public static PhotoPickEvaluation Evaluate(IReadOnlyList<PhotoPickRequest> sent, RecipePhotoOutputPayload output)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(output);

        var entries = new Dictionary<string, List<RecipePhotoPickPayload>>(StringComparer.Ordinal);
        foreach (var entry in output.Picks)
        {
            if (entry.RecipeRef is null || entry.RecipeRef.Length > TranslationLimits.MaxKeyLength)
            {
                continue;
            }

            if (!entries.TryGetValue(entry.RecipeRef, out var list))
            {
                entries[entry.RecipeRef] = list = [];
            }

            list.Add(entry);
        }

        var decided = new List<PhotoPick>();
        var retry = new List<PhotoPickRequest>();
        int invalidSlug = 0, missing = 0, duplicated = 0;
        foreach (var request in sent)
        {
            if (!entries.TryGetValue(request.RecipeRef, out var list))
            {
                missing++;
                retry.Add(request);
            }
            else if (list.Count > 1)
            {
                duplicated++;
                retry.Add(request);
            }
            else if (string.IsNullOrEmpty(list[0].Slug))
            {
                decided.Add(new PhotoPick(request.RecipeRef, null));
            }
            else if (ResolveSlug(request, list[0].Slug) is { } slug)
            {
                decided.Add(new PhotoPick(request.RecipeRef, slug));
            }
            else
            {
                invalidSlug++;
                retry.Add(request);
            }
        }

        return new PhotoPickEvaluation(decided, retry, invalidSlug, missing, duplicated);
    }

    private static string? ResolveSlug(PhotoPickRequest request, string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)
            || PlainTextRules.Check(slug, "slug", PhotoPickLimits.MaxSlugLength, allowEmpty: false, allowNewLines: false) is not null)
        {
            return null;
        }

        foreach (var candidate in request.Candidates)
        {
            if (string.Equals(candidate.Slug, slug, StringComparison.Ordinal))
            {
                return candidate.Slug;
            }
        }

        return null;
    }
}
