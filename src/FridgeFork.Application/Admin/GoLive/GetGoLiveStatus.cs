using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.GoLive;

/// <summary>Approvals in one ISO week.</summary>
/// <param name="WeekStart">The Monday (UTC) the week starts on.</param>
/// <param name="Count">Translations approved that week (and still reviewed).</param>
public sealed record WeeklyApprovalsDto(DateOnly WeekStart, int Count);

/// <summary>Review progress of one language.</summary>
/// <param name="Lang">en or fi; bg too when some catalogue recipes have another source language.</param>
/// <param name="Reviewed">Reviewed translations.</param>
/// <param name="Total">Catalogue translations in this language that need review (source-language text excluded).</param>
/// <param name="Remaining">Total minus reviewed.</param>
/// <param name="PercentReviewed">0..100, one decimal.</param>
/// <param name="ApprovalsPerWeek">The last 8 weeks, oldest first, weeks without approvals included as 0.</param>
/// <param name="WeeklyPace">Average approvals per week over the last 4 weeks (current week included).</param>
/// <param name="EstimatedFinishDate">At that pace; today when nothing remains; null when the pace is 0.</param>
public sealed record GoLiveLanguageDto(
    Language Lang,
    int Reviewed,
    int Total,
    int Remaining,
    double PercentReviewed,
    IReadOnlyList<WeeklyApprovalsDto> ApprovalsPerWeek,
    double WeeklyPace,
    DateOnly? EstimatedFinishDate);

/// <summary>The launch gate: 100% of every non-source translation reviewed (EN and FI; BG for English-source recipes).</summary>
/// <param name="TotalRecipes">Catalogue recipes.</param>
/// <param name="Languages">en and fi, plus bg when it has translations to review.</param>
/// <param name="EstimatedFinishDate">The later of the languages' dates; null when one cannot be estimated.</param>
/// <param name="LaunchGateMet">True when every non-source translation in the listed languages is reviewed (and there is at least one recipe).</param>
/// <param name="GeneratedAt">When this was computed.</param>
public sealed record GoLiveStatusResponse(
    int TotalRecipes,
    IReadOnlyList<GoLiveLanguageDto> Languages,
    DateOnly? EstimatedFinishDate,
    bool LaunchGateMet,
    DateTimeOffset GeneratedAt);

/// <summary>
/// Use case: review progress for the go-live page and the deploy pipeline's launch gate. Allowed for admins (with
/// TOTP) or callers presenting the ops key. Read-only.
/// </summary>
public sealed class GetGoLiveStatusHandler(IGoLiveStatsReader reader, ICurrentUser caller, TimeProvider timeProvider)
{
    public const int WeeksShown = 8;
    public const int PaceWeeks = 4;

    public async Task<GoLiveStatusResponse> HandleAsync(CancellationToken cancellationToken)
    {
        if (!caller.HasOpsKey)
        {
            caller.RequireAdmin();
        }

        var now = timeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var thisMonday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var firstWeek = thisMonday.AddDays(-7 * (WeeksShown - 1));

        var stats = await reader.GetAsync(firstWeek.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), cancellationToken);

        // EN and FI always count towards the gate. BG counts only when some catalogue recipes have another source
        // language (English imports), i.e. when there are Bulgarian translations to review.
        var languages = stats.Languages
            .Where(l => l.Lang != Language.Bg || l.Total > 0)
            .OrderBy(l => l.Lang)
            .Select(l => ForLanguage(l, firstWeek, thisMonday, today))
            .ToList();

        DateOnly? finish = languages.Count == 0 || languages.Any(l => l.EstimatedFinishDate is null)
            ? null
            : languages.Max(l => l.EstimatedFinishDate);

        var gateMet = stats.TotalRecipes > 0 && languages.Count > 0 && languages.All(l => l.Total > 0 && l.Remaining == 0);
        return new GoLiveStatusResponse(stats.TotalRecipes, languages, finish, gateMet, now);
    }

    private static GoLiveLanguageDto ForLanguage(GoLiveLanguageStats stats, DateOnly firstWeek, DateOnly thisMonday, DateOnly today)
    {
        var byWeek = stats.ApprovalsPerWeek
            .GroupBy(w => w.WeekStart)
            .ToDictionary(g => g.Key, g => g.Sum(w => w.Count));
        var weeks = Enumerable.Range(0, WeeksShown)
            .Select(i => firstWeek.AddDays(7 * i))
            .Select(week => new WeeklyApprovalsDto(week, byWeek.GetValueOrDefault(week)))
            .ToList();

        var paceFrom = thisMonday.AddDays(-7 * (PaceWeeks - 1));
        var pace = weeks.Where(w => w.WeekStart >= paceFrom).Sum(w => w.Count) / (double)PaceWeeks;

        var remaining = Math.Max(0, stats.Total - stats.Reviewed);
        DateOnly? finish = remaining == 0
            ? today
            : pace > 0 ? today.AddDays((int)Math.Ceiling(remaining / pace * 7)) : null;
        var percent = stats.Total == 0 ? 0 : Math.Round(100.0 * stats.Reviewed / stats.Total, 1);

        return new GoLiveLanguageDto(stats.Lang, stats.Reviewed, stats.Total, remaining, percent, weeks, Math.Round(pace, 1), finish);
    }
}
