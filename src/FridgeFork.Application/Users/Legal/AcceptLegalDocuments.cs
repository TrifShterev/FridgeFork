using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users.Legal;

/// <summary>Stable <c>code</c> values of the legal re-acceptance problems.</summary>
public static class LegalProblemCodes
{
    /// <summary>400 <c>validation</c>: <c>documents</c> is not exactly the pending set (<c>pendingLegal.documents</c>).</summary>
    public const string DocumentsMismatch = "legal-documents-mismatch";

    /// <summary>400 <c>validation</c>: <c>version</c> is not the version in force (<c>legalVersion</c>).</summary>
    public const string VersionMismatch = "legal-version-mismatch";
}

/// <summary>Accepting the changed legal documents (<c>POST /api/v1/me/legal-acceptance</c>).</summary>
/// <param name="Version">The version shown to the user: must equal the current <c>legalVersion</c> (<c>pendingLegal.version</c>).</param>
/// <param name="Documents">The documents accepted: exactly <c>pendingLegal.documents</c> (any order).</param>
public sealed record AcceptLegalDocumentsRequest(string Version, IReadOnlyList<ConsentKind> Documents);

/// <summary>Rules for <see cref="AcceptLegalDocumentsRequest"/> (the pending set itself is checked by the handler).</summary>
public sealed class AcceptLegalDocumentsRequestValidator : AbstractValidator<AcceptLegalDocumentsRequest>
{
    public AcceptLegalDocumentsRequestValidator()
    {
        RuleFor(r => r.Version)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .WithErrorCode(LegalProblemCodes.VersionMismatch)
            .WithMessage($"'version' must be the current legal version ({LegalDocuments.CurrentVersion}).")
            .Equal(LegalDocuments.CurrentVersion, StringComparer.Ordinal)
            .WithErrorCode(LegalProblemCodes.VersionMismatch)
            .WithMessage($"'version' must be the current legal version ({LegalDocuments.CurrentVersion}).");

        RuleFor(r => r.Documents)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(d => d.Count <= LegalDocuments.AllConsents.Count)
            .WithMessage($"'documents' may hold at most {LegalDocuments.AllConsents.Count} documents.")
            .Must(d => d.Distinct().Count() == d.Count)
            .WithMessage("'documents' must not repeat a document.");

        RuleForEach(r => r.Documents).IsInEnum();
    }
}

/// <summary>
/// Use case: the signed-in user accepts the legal documents that changed since they last accepted them.
/// <list type="bullet">
/// <item>Nothing pending: a no-op (no rows, no audit).</item>
/// <item><c>documents</c> must be exactly the pending set (<see cref="LegalDocuments.PendingFor"/>); otherwise 400
/// <c>validation</c> on <c>documents</c> with <c>code</c> = <c>legal-documents-mismatch</c>.</item>
/// <item>Appends one <c>UserConsent</c> row per document with <see cref="LegalDocuments.CurrentVersion"/> and now.</item>
/// <item>Audited as <c>account.legal-accepted</c> with the version and the documents (no personal data).</item>
/// </list>
/// Admins and SuperAdmins go through the same flow.
/// </summary>
public sealed class AcceptLegalDocumentsHandler(
    IUserConsents consents,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task HandleAsync(AcceptLegalDocumentsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();

        var pending = LegalDocuments.PendingFor(await consents.GetAcceptedAsync(userId, cancellationToken));
        if (pending.Count == 0)
        {
            return;
        }

        if (!request.Documents.ToHashSet().SetEquals(pending))
        {
            throw new ValidationException(
            [
                new ValidationFailure("documents", "'documents' must be exactly the documents waiting to be accepted (pendingLegal.documents).")
                {
                    ErrorCode = LegalProblemCodes.DocumentsMismatch,
                },
            ]);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await consents.RecordAsync(userId, pending, LegalDocuments.CurrentVersion, now, cancellationToken);

        await audit.WriteAsync(
            new AuditEntry(
                userId,
                AuditActions.LegalAccepted,
                "User",
                userId.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["version"] = LegalDocuments.CurrentVersion,
                    ["documents"] = pending.Select(kind => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString())).ToArray(),
                })),
            cancellationToken);
    }
}

/// <summary>
/// The write gate: whether the account still has changed legal documents to accept. One small query
/// (<see cref="IUserConsents.GetAcceptedAsync"/>); the API caches the "up to date" answer.
/// </summary>
public sealed class LegalAcceptanceGate(IUserConsents consents)
{
    /// <summary>True when at least one document is pending for <paramref name="userId"/>.</summary>
    public async Task<bool> IsPendingAsync(Guid userId, CancellationToken cancellationToken) =>
        LegalDocuments.PendingFor(await consents.GetAcceptedAsync(userId, cancellationToken)).Count > 0;
}
