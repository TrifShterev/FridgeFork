using FridgeFork.Api.Auth;
using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// SnapMyFridge (<c>/me/fridge/scans</c>): fridge photo → AI detections → user review → My Fridge. Mapped on the
/// <c>/me/fridge</c> group, so signed-in users only (guests 401), <c>no-store</c>, tag <c>Me</c>. Every handler checks the
/// level itself: Pro and above (403 <c>feature-requires-pro</c> below; 403 <c>feature-in-beta</c> for Pro and above while a
/// beta raises <c>SnapFridge:MinLevel</c>). The owner is always the caller from the access
/// token; another user's scan id answers 404. Also the admin statistics (<c>/admin/fridge-scans/stats</c>).
/// </summary>
internal static class FridgeScanEndpoints
{
    /// <summary>The upload request limit: the 5 MB file plus multipart overhead. The file itself is checked against 5 MB.</summary>
    public const long MaxScanRequestBytes = 6 * 1024 * 1024;

    /// <summary>The header that makes a scan upload safe to retry.</summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>The multipart field that carries the photo.</summary>
    public const string ScanFileField = "file";

    public static RouteGroupBuilder MapFridgeScans(this RouteGroupBuilder fridge)
    {
        ArgumentNullException.ThrowIfNull(fridge);
        var scans = fridge.MapGroup("/scans");

        // The form is read by hand, after the access check: binding IFormFile would make routing answer 415 to a
        // non-multipart body before authentication (guests 401) and the level check (403) had run.
        scans.MapPost(string.Empty, async Task<Results<Ok<FridgeScanDto>, ValidationProblem, ProblemHttpResult>> (
                [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
                ScanFridgePhotoHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                await handler.EnsureAccessAsync(cancellationToken);
                if (!context.Request.HasFormContentType)
                {
                    return Problems.Create(
                        context,
                        StatusCodes.Status415UnsupportedMediaType,
                        ProblemTypes.UnsupportedMediaType,
                        ProblemMessages.TitleUnsupportedMediaType);
                }

                IFormFile? file;
                try
                {
                    file = (await context.Request.ReadFormAsync(cancellationToken)).Files.GetFile(ScanFileField);
                }
                catch (InvalidDataException)
                {
                    // Over the multipart limits (what form binding answered with 413).
                    return Problems.Create(
                        context,
                        StatusCodes.Status413PayloadTooLarge,
                        ProblemTypes.PayloadTooLarge,
                        ProblemMessages.TitlePayloadTooLarge,
                        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "image-too-large" });
                }

                await using var content = file?.OpenReadStream() ?? Stream.Null;
                var command = new ScanFridgePhotoCommand(content, file?.Length ?? 0, idempotencyKey);
                if (await ValidationFilter<ScanFridgePhotoCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, context.GetRequestLanguage(), cancellationToken));
            })
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxScanRequestBytes))
            // Keep the whole upload in memory: the photo is never spooled to a temp file.
            .WithFormOptions(
                multipartBodyLengthLimit: MaxScanRequestBytes,
                memoryBufferThreshold: (int)MaxScanRequestBytes)
            .RequireRateLimiting(RateLimits.FridgeScan)
            .AddOpenApiOperationTransformer(OpenApiTransformers.MultipartFileBody(ScanFileField))
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ScanMyFridgePhoto")
            .WithSummary("Scan a fridge photo (SnapMyFridge)")
            .WithDescription(
                "`multipart/form-data` with one photo in the field `file`: JPEG, PNG or WebP (checked by its signature), at " +
                "most 5 MB and 50 megapixels. Optional header `Idempotency-Key` (1–64 printable ASCII characters, one per " +
                "photo): a retry with the same key returns the same scan. The photo is re-encoded in memory (EXIF and GPS " +
                "removed, longest edge 1,280 px), sent once to the AI and never stored; only its fingerprint is kept. The " +
                "same photo again within 24 hours returns the earlier scan (`repeated` = true) with no AI call and no quota " +
                "used. Returns the proposals for review: nothing is added to the fridge until `POST .../confirm`. Pro and " +
                "above. Errors: 400 `validation` (no or empty file, bad key), 400 `code` = `invalid-image` (unreadable), " +
                "403 `code` = `feature-requires-pro` (below Pro) or `feature-in-beta` (Pro and above while a limited beta " +
                "holds the feature back; see `capabilities.snapFridgeInBeta`), 403 `code` = `feature-disabled` (switched " +
                "off), 413 `code` = `image-too-large`, 415 `code` = `unsupported-image`, " +
                "429 `code` = `scan-quota-exceeded` (Pro: 3 per rolling 24 hours; with `Retry-After`, `limit`, `used`, `resetsAt` = the oldest counted scan + 24 h) " +
                "or 429 `too-many-requests` (6 a minute), 503 `code` = `scan-unavailable` with `Retry-After` (the photo " +
                "could not be analysed, or the monthly capacity is used up; no quota used). Image errors never use quota.");

        scans.MapGet("/quota", async (GetScanQuotaHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetMyScanQuota")
            .WithSummary("My SnapMyFridge quota (rolling 24 hours)")
            .WithDescription(
                "A rolling 24-hour window, not a calendar day: a scan counts for 24 hours after it was made. `dailyLimit` " +
                "(scans per 24 hours: 3 for Pro; null for Premium and above), `usedToday` (scans counted in the last 24 " +
                "hours), `remaining` (null without a limit) and `resetsAt` (the oldest counted scan + 24 h, when one more " +
                "scan is free; now + 24 h when none is counted). Pro and above (403 `code` = `feature-requires-pro` below, " +
                "`feature-in-beta` during a limited beta).");

        scans.MapGet(string.Empty, async Task<Results<Ok<FridgeScanListResponse>, ValidationProblem>> (
                [FromQuery(Name = "page")] int? page,
                [FromQuery(Name = "pageSize")] int? pageSize,
                ListScansHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new ListScansQuery(page ?? 1, pageSize ?? SnapFridgeRules.DefaultPageSize);
                if (await ValidationFilter<ListScansQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListMyScans")
            .WithSummary("My scan history")
            .WithDescription(
                "Newest first; `page` from 1, `pageSize` 1–50 (default 20). Completed, confirmed and discarded scans; " +
                "history is kept for 90 days. Pro and above.");

        scans.MapGet("/{id:guid}", async Task<Results<Ok<FridgeScanDto>, ValidationProblem>> (
                Guid id,
                GetScanHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new ScanIdQuery(id);
                if (await ValidationFilter<ScanIdQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, context.GetRequestLanguage(), cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetMyScan")
            .WithSummary("One of my scans")
            .WithDescription(
                "The scan with its detections (product names in the request language) and `alreadyInFridge` as the fridge is " +
                "now. 404 for an unknown id or another user's scan. Pro and above.");

        scans.MapPost("/{id:guid}/confirm", async Task<Results<Ok<ConfirmScanResponse>, ValidationProblem>> (
                Guid id,
                ConfirmScanRequest body,
                ConfirmScanHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new ConfirmScanCommand(id, body);
                if (await ValidationFilter<ConfirmScanCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ConfirmMyScan")
            .WithSummary("Put the ticked products of a scan in my fridge")
            .WithDescription(
                "`items`: the ticked products only (0–100, no product or detection twice). Each has the `detectionId` it " +
                "comes from (null for a product the AI missed), an active catalogue `productId` (400 on " +
                "`items[i].productId` otherwise; an unmatched detection needs a product the user picked), and optional " +
                "`quantity` and `expiresOn` typed by the user. Products not in the fridge are added (source `scan`); a " +
                "product already there keeps its row and changes only where a new `quantity` or `expiresOn` was sent. " +
                "Nothing is ever removed or lowered. Detections not listed are recorded as rejected. 404 unknown scan; 409 " +
                "`code` = `scan-already-confirmed`, `scan-not-confirmable` (still processing or failed) or `fridge-full` " +
                "(nothing added). Pro and above.");

        scans.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                DeleteScanHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new ScanIdQuery(id);
                if (await ValidationFilter<ScanIdQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(query, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DeleteMyScan")
            .WithSummary("Delete a scan from my history")
            .WithDescription("Removes the history entry only; the fridge is never touched. 404 for an unknown id or another user's scan. Pro and above.");

        return fridge;
    }

    /// <summary>The admin statistics (<c>/admin/fridge-scans</c>): Admin role signed in with TOTP; <c>no-store</c>.</summary>
    public static RouteGroupBuilder MapAdminFridgeScans(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var admin = v1.MapGroup("/admin/fridge-scans")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.Admin)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("/stats", async Task<Results<Ok<FridgeScanStatsResponse>, ValidationProblem>> (
                [FromQuery(Name = "days")] int? days,
                [FromQuery(Name = "top")] int? top,
                FridgeScanStatsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new FridgeScanStatsQuery(days ?? 30, top ?? 25);
                if (await ValidationFilter<FridgeScanStatsQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("GetFridgeScanStats")
            .WithSummary("SnapMyFridge statistics")
            .WithDescription(
                "Per UTC day over the last `days` (1–90, default 30): scans, failures, fallbacks, poor photos, confirmations, " +
                "cost, average latency, and the failure, fallback, acceptance, edit and rejection rates (the Ready tier's " +
                "acceptance separately). Also the month-to-date count against the monthly cap and the `top` (1–100, default " +
                "25) labels that matched no catalogue product. Admin and above.");

        return v1;
    }
}
