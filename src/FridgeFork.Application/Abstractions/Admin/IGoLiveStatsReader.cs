using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.Admin;

/// <summary>
/// Review progress for <c>GET /admin/go-live-status</c> (Wave 2.2; also read by the deploy pipeline's launch gate).
/// Implemented by domain-data, registered <b>scoped</b> by <c>AddPersistence()</c>. Read-only, catalogue recipes only,
/// soft-deleted recipes (<c>Recipe.DeletedAt</c> set) excluded (they do not count towards the launch gate).
/// The handler derives the weekly pace and the estimated finish date from these numbers.
/// </summary>
public interface IGoLiveStatsReader
{
    /// <param name="approvalsSinceUtc">Start of the approvals-per-week window (UTC).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<GoLiveStats> GetAsync(DateTime approvalsSinceUtc, CancellationToken cancellationToken);
}

/// <summary>Progress per language.</summary>
/// <param name="TotalRecipes">Catalogue recipes (any visibility).</param>
/// <param name="Languages">One entry each for Bg, En and Fi (Bg may be omitted or have Total 0 when no catalogue recipe has a non-Bulgarian source).</param>
public sealed record GoLiveStats(int TotalRecipes, IReadOnlyList<GoLiveLanguageStats> Languages);

/// <summary>Progress of one language.</summary>
/// <param name="Lang">Bg, En or Fi.</param>
/// <param name="Reviewed">Catalogue translations in this language with status Reviewed.</param>
/// <param name="Total">Catalogue translations in this language that need review: every status except Source (the recipe's own source text, BG for the original catalogue and EN for imported English recipes, is never reviewed).</param>
/// <param name="ApprovalsPerWeek">
/// Translations currently Reviewed, grouped by the ISO week (Monday, UTC) of their ReviewedAt, from the window start;
/// weeks without approvals are omitted. Ordered by week.
/// </param>
public sealed record GoLiveLanguageStats(
    Language Lang,
    int Reviewed,
    int Total,
    IReadOnlyList<WeeklyApprovals> ApprovalsPerWeek);

/// <summary>Approvals in one week.</summary>
/// <param name="WeekStart">The Monday the week starts on (UTC date).</param>
/// <param name="Count">Approvals that week.</param>
public sealed record WeeklyApprovals(DateOnly WeekStart, int Count);
