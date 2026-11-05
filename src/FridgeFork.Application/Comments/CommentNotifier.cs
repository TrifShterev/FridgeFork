using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Comments;

/// <summary>
/// E-mails the people a new comment concerns, after it is committed. Best effort: nothing here fails the post. A failed
/// lookup or send is logged (without recipients or text) and swallowed; nothing is sent when <c>App:PublicWebBaseUrl</c>
/// is not configured (no link).
/// </summary>
public sealed partial class CommentNotifier(
    ICommentRecipientsReader recipients,
    IEmailSender email,
    AppOptions app,
    ILogger<CommentNotifier> logger)
{
    /// <summary>
    /// The recipients of <paramref name="comment"/>: the author of the answered comment (<see cref="CommentNotificationKind.Reply"/>)
    /// and, on a User recipe, the recipe's author (<see cref="CommentNotificationKind.RecipeComment"/>; Reply wins when it is the
    /// same person). Without duplicates, never the poster, never an erased account, never anyone with <c>CommentEmails</c> off.
    /// </summary>
    public static IReadOnlyList<(Guid UserId, CommentNotificationKind Kind)> RecipientsOf(
        CommentRecord comment,
        CommentRecipe recipe,
        CommentRecord? replyTo)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(recipe);
        var result = new List<(Guid, CommentNotificationKind)>(2);
        if (replyTo?.AuthorId is { } answered && answered != comment.AuthorId)
        {
            result.Add((answered, CommentNotificationKind.Reply));
        }

        if (recipe.Origin == Origin.User && recipe.AuthorId is { } author && author != comment.AuthorId && result.All(r => r.Item1 != author))
        {
            result.Add((author, CommentNotificationKind.RecipeComment));
        }

        return result;
    }

    /// <summary>Sends the e-mails for a committed comment. Never throws (except on cancellation).</summary>
    public async Task NotifyAsync(CommentRecord comment, CommentRecipe recipe, CommentRecord? replyTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(recipe);

        var targets = RecipientsOf(comment, recipe, replyTo);
        if (targets.Count == 0)
        {
            return;
        }

        var baseUrl = app.NormalizedBaseUrl();
        if (baseUrl is null)
        {
            LogNoBaseUrl(logger);
            return;
        }

        IReadOnlyList<CommentRecipient> accounts;
        try
        {
            accounts = await recipients.GetAsync([.. targets.Select(t => t.UserId)], cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLookupFailed(logger, ex.GetType().Name);
            return;
        }

        foreach (var (userId, kind) in targets)
        {
            var account = accounts.FirstOrDefault(a => a.UserId == userId);
            if (account is null || !account.CommentEmails || string.IsNullOrWhiteSpace(account.Email))
            {
                continue;
            }

            var language = account.PreferredLanguage ?? LanguageCodes.Default;
            try
            {
                var link = CommentNotificationEmail.Link(baseUrl, language, recipe.Slug, comment.Id);
                await email.SendAsync(
                    CommentNotificationEmail.Create(account.Email, language, kind, comment.AuthorName, comment.Body, link),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSendFailed(logger, ex.GetType().Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "App:PublicWebBaseUrl is not configured; comment e-mails are not sent")]
    private static partial void LogNoBaseUrl(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The comment e-mail recipients could not be read ({ExceptionType})")]
    private static partial void LogLookupFailed(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A comment e-mail could not be sent ({ExceptionType})")]
    private static partial void LogSendFailed(ILogger logger, string exceptionType);
}
