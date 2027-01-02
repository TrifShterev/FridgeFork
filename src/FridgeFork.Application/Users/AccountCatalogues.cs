using System.Text.RegularExpressions;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users;

/// <summary>
/// The legal documents the user accepts at sign-up (Terms, conduct rules, content licence, Privacy Notice), their change
/// log and which of them an account still has to accept.
/// </summary>
public static class LegalDocuments
{
    /// <summary>
    /// The version of the documents in force: always the last entry of <see cref="History"/>. Sign-up and
    /// <c>POST /me/legal-acceptance</c> must send exactly this.
    /// </summary>
    public const string CurrentVersion = "2027-01-02";

    /// <summary>Every agreement, each recorded separately (<c>UserConsent</c>).</summary>
    public static IReadOnlyList<ConsentKind> AllConsents { get; } =
        [ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy];

    /// <summary>
    /// The change log, oldest first: each version and the documents whose text changed in it. Reconstructed from git (the
    /// <c>LegalDocuments.CurrentVersion</c> constant, <c>web/src/features/legal/legalVersion.ts</c> and the <c>legal.*</c> /
    /// <c>snapFridge.privacy.*</c> keys of <c>web/src/i18n/*.json</c>):
    /// <list type="bullet">
    /// <item><c>2026-11-06</c> (commit 287ee00, sign-up wizard): the first version; all four documents. Consents (and the
    /// <c>UserConsents</c> table) exist only since this version, so no row carries an older one.</item>
    /// <item><c>2026-11-13</c> (commit d6020ba, "SnapMyFridge tests and GDPR update"): Privacy Notice only (SnapMyFridge
    /// photos in data collected, purposes, processors, US transfers, 90-day scan retention, the local-storage notice).</item>
    /// <item><c>2026-11-13.2</c>: Terms of Use only (the plans paragraph: Free, Pro and Premium with their own spin, save,
    /// print and SnapMyFridge limits).</item>
    /// <item><c>2026-11-19</c> (CompanyAdmin): Terms of Use and Privacy Notice. The operator identity (Shterev TD, Business
    /// ID 2757634-1, registered in Finland; Finnish law and courts) replaces the placeholders, the terms get a "Company
    /// accounts" section (and the personal-use clause an exception for company accounts), and the privacy notice says what
    /// a company's CompanyAdmin can see and change.</item>
    /// <item><c>2026-11-26</c> (Kitchen redesign + SEO, W11): Privacy Notice only. Google Analytics 4 behind consent
    /// (Consent Mode v2): processor Google Ireland, <c>_ga</c> cookies only after Accept, events and page views without
    /// personal data, 2-month retention; withdraw via Cookie settings.</item>
    /// <item><c>2026-11-29</c> (subscription billing, DRAFT pending lawyer review): Terms of Use and Privacy Notice. Terms:
    /// plans and payments (prices incl. VAT, auto-renewing card / Klarna / SEPA Direct Debit, prepaid MobilePay / bank-transfer
    /// years without renewal), cancellation (renewal stops, access to the period end, no refund), the statutory 14-day right
    /// of withdrawal with the online withdrawal function ("Withdraw from contract here" + "Confirm withdrawal", e-mail
    /// acknowledgement with date and time) and the model form, proportionate compensation after a requested early start
    /// (none while the "start now" box is pre-ticked), service-defect refunds (Directive 2019/770), and the Klarna note
    /// (withdrawing also ends the linked Klarna credit). Privacy: Stripe as payment processor, the billing records kept for
    /// accounting retention, and the IP address / user agent stored with the "start now" consent as evidence.</item>
    /// <item><c>2026-12-13</c> (plans + pricing update): Terms of Use and Privacy Notice. Terms: the plans and prices (Free,
    /// Pro, Premium and Business, all prices incl. VAT), regional prices (a lower Bulgaria price list, fixed per account at
    /// registration from the sign-up country), the 7-day free trial (once per account), Business as a B2B plan for
    /// organizations (priced per kitchen, business terms rather than consumer terms) and the AI wording (no AI web recipe
    /// search). Privacy: web recipe search removed from the AI uses.</item>
    /// <item><c>2027-01-02</c> (sign-in cookies + AI service wording): Privacy Notice only. The storage section now says that
    /// signing in with, or connecting, Google or Facebook sets a few more strictly necessary cookies for at most 15 minutes;
    /// the processors and transfers sections describe the AI service by category instead of by its vendor name (the
    /// processing did not change).</item>
    /// </list>
    /// To publish a change: append an entry naming only the documents whose text changed and set
    /// <see cref="CurrentVersion"/> to its version. A stored version that is not in this list (unknown, older) counts as
    /// having accepted nothing, so every document is asked again.
    /// </summary>
    public static IReadOnlyList<LegalChange> History { get; } =
    [
        new("2026-11-06", [ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy]),
        new("2026-11-13", [ConsentKind.Privacy]),
        new("2026-11-13.2", [ConsentKind.Terms]),
        new("2026-11-19", [ConsentKind.Terms, ConsentKind.Privacy]),
        new("2026-11-26", [ConsentKind.Privacy]),
        new("2026-11-29", [ConsentKind.Terms, ConsentKind.Privacy]),
        new("2026-12-13", [ConsentKind.Terms, ConsentKind.Privacy]),
        new("2027-01-02", [ConsentKind.Privacy]),
    ];

    /// <summary>
    /// The documents the account still has to accept, in <see cref="AllConsents"/> order: for each document, the newest
    /// change log entry that touched it versus the newest version of it the account accepted. An account with no consent
    /// rows (created before sign-up, by an admin or by the importer) has all four pending. Empty when nothing is pending.
    /// </summary>
    public static IReadOnlyList<ConsentKind> PendingFor(IEnumerable<AcceptedConsent>? accepted)
    {
        var rows = accepted?.ToList() ?? [];
        var pending = new List<ConsentKind>(AllConsents.Count);
        foreach (var kind in AllConsents)
        {
            var latestChange = LatestChangeIndex(kind);
            var acceptedIndex = rows
                .Where(r => r.Kind == kind)
                .Select(r => IndexOf(r.Version))
                .DefaultIfEmpty(-1)
                .Max();
            if (acceptedIndex < latestChange)
            {
                pending.Add(kind);
            }
        }

        return pending;
    }

    /// <summary>What the account still has to accept, or null when it is up to date (see <see cref="PendingFor"/>).</summary>
    public static PendingLegalDto? PendingLegalFor(IEnumerable<AcceptedConsent>? accepted)
    {
        var pending = PendingFor(accepted);
        return pending.Count == 0 ? null : new PendingLegalDto(CurrentVersion, pending);
    }

    /// <summary>The position of <paramref name="version"/> in <see cref="History"/>, or -1 when it is not listed.</summary>
    private static int IndexOf(string? version)
    {
        for (var i = 0; i < History.Count; i++)
        {
            if (string.Equals(History[i].Version, version, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static int LatestChangeIndex(ConsentKind kind)
    {
        for (var i = History.Count - 1; i >= 0; i--)
        {
            if (History[i].Documents.Contains(kind))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>One entry of the legal change log: a version and the documents whose text changed in it.</summary>
/// <param name="Version">The version label (for example <c>2026-11-13</c>; at most 20 characters).</param>
/// <param name="Documents">The documents that changed in this version.</param>
public sealed record LegalChange(string Version, IReadOnlyList<ConsentKind> Documents);

/// <summary>Legal documents the signed-in user must accept before changing anything (<c>POST /me/legal-acceptance</c>).</summary>
/// <param name="Version">The version to accept (the current <c>legalVersion</c>); send it back as is.</param>
/// <param name="Documents">The changed documents still to accept: <c>terms</c>, <c>conduct</c>, <c>contentLicence</c>, <c>privacy</c>.</param>
public sealed record PendingLegalDto(string Version, IReadOnlyList<ConsentKind> Documents);

/// <summary>The built-in preset avatars (the web app draws them; the server only checks the id).</summary>
public static class AvatarPresets
{
    /// <summary>The 12 preset ids.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        "tomato", "avocado", "carrot", "egg", "lemon", "mushroom",
        "pepper", "broccoli", "strawberry", "cheese", "croissant", "chef-hat",
    ];

    /// <summary>True when <paramref name="presetId"/> is one of <see cref="All"/> (exact, case-sensitive).</summary>
    public static bool IsKnown(string? presetId) => presetId is not null && All.Contains(presetId, StringComparer.Ordinal);
}

/// <summary>
/// Keys of stored media: <c>{folder}/{32 lower-case hex}.{ext}</c>, e.g. <c>avatars/0f…e1.webp</c>. Random (never derived
/// from user input), so a key reveals nothing and cannot be guessed; <see cref="IsValid"/> is the only gate between a URL
/// and the store (no dots, slashes or anything else that could walk a path).
/// </summary>
public static partial class MediaKeys
{
    public const string AvatarFolder = "avatars";

    public const string RecipeFolder = "recipes";

    /// <summary>The public path of a key under the API: <c>/api/v1/media/{key}</c>.</summary>
    public const string PublicPathPrefix = "/api/v1/media/";

    /// <summary>A new random avatar key.</summary>
    public static string NewAvatarKey(string extension) =>
        $"{AvatarFolder}/{Guid.NewGuid():N}.{extension}";

    /// <summary>A new random recipe photo key.</summary>
    public static string NewRecipeKey(string extension) =>
        $"{RecipeFolder}/{Guid.NewGuid():N}.{extension}";

    /// <summary>True for a well-formed key (see the class summary).</summary>
    public static bool IsValid(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>The MIME type for a valid key's extension.</summary>
    public static string ContentTypeOf(string key) =>
        key.EndsWith(".webp", StringComparison.Ordinal) ? "image/webp" : "application/octet-stream";

    /// <summary>The URL path the web app loads the image from.</summary>
    public static string PublicPath(string key) => PublicPathPrefix + key;

    /// <summary>The URL path for a stored key, or null when there is no key or it is not well-formed.</summary>
    public static string? PublicPathOrNull(string? key) => IsValid(key) ? PublicPath(key!) : null;

    // \z, not $: $ also matches before a final line feed.
    [GeneratedRegex(@"^(avatars|recipes)/[0-9a-f]{32}\.webp\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex KeyPattern();
}
