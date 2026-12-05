using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Account;

/// <summary>
/// The "Download my data" file (<c>GET /api/v1/me/export</c>; GDPR Art. 15 access and Art. 20 portability): everything
/// the account owns, as JSON. No credentials (password hash, authenticator key, recovery codes, tokens) are ever in it.
/// </summary>
/// <param name="SchemaVersion">The version of this file's layout (1 today); it changes only when a field is removed or renamed.</param>
/// <param name="ExportedAt">When the file was made (UTC).</param>
/// <param name="Language">The language product and recipe names are in (the request language; Bulgarian where there is no translation).</param>
/// <param name="Data">The account's data: profile, every fridge (hidden ones included) with its items, saved recipes and menus, custom menus, cookbooks, meal plan, shopping list, own recipes, comments, recipe ratings, SnapMyFridge scans, legal acceptances, billing records and the Smart Shopping Basket data (remembered shop per country and retailer access grants made directly to the user; `shoppingBasket`).</param>
public sealed record UserDataExportDocument(int SchemaVersion, DateTimeOffset ExportedAt, Language Language, UserDataExport Data)
{
    /// <summary>The current <see cref="SchemaVersion"/>.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The download's file name: <c>fridgefork-data-YYYY-MM-DD.json</c> (the UTC date of <see cref="ExportedAt"/>).</summary>
    public string FileName() =>
        $"fridgefork-data-{ExportedAt.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}.json";
}

/// <summary>
/// Use case: the signed-in caller downloads all their data. Any signed-in account; the owner is always the caller from the
/// access token. 404 when the account no longer exists (deleted meanwhile). Audited as <c>account.data-exported</c>
/// (target the user, with the language), like the other privacy-relevant account actions. Read-only otherwise: no plan
/// sync runs, items hidden by a downgrade are included and flagged.
/// </summary>
public sealed class ExportMyDataHandler(
    IUserDataExportStore store,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<UserDataExportDocument> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var data = await store.GetAsync(userId, language, cancellationToken)
            ?? throw new EntityNotFoundException("User", userId.ToString());

        var now = timeProvider.GetUtcNow();
        await audit.WriteAsync(
            new AuditEntry(
                userId,
                AuditActions.DataExported,
                "User",
                userId.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["lang"] = LanguageCodes.ToCode(language),
                    ["schemaVersion"] = UserDataExportDocument.CurrentSchemaVersion,
                })),
            cancellationToken);

        return new UserDataExportDocument(UserDataExportDocument.CurrentSchemaVersion, now, language, data);
    }
}
