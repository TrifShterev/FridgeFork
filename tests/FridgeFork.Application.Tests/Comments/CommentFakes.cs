using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Comments;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Comments;

/// <summary>Builders for the comment records and recipes the tests feed to the pure view and notifier code.</summary>
internal static class CommentMake
{
    public static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    public static readonly Guid RecipeId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    public static Guid Id(int n) => new(n, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]);

    public static Guid User(int n) => new(0, 0, (short)n, [0, 0, 0, 0, 0, 0, 0, 2]);

    public static CommentRecipe Recipe(Origin origin = Origin.User, Guid? authorId = null, string slug = "pancakes") =>
        new(RecipeId, slug, origin, Visibility.Public, authorId, new Dictionary<Language, TranslationStatus> { [Language.Bg] = TranslationStatus.Source });

    public static CommentRecord Comment(
        int n,
        Guid? authorId = null,
        string? authorName = "Ann",
        int? threadId = null,
        int? replyToId = null,
        string body = "body",
        int minute = 0,
        DateTime? editedAt = null,
        bool editedByAdmin = false,
        bool deleted = false,
        bool hidden = false,
        bool authorErased = false) =>
        new(
            Id(n),
            RecipeId,
            authorErased ? null : authorId ?? User(n),
            authorErased ? null : authorName,
            threadId is { } t ? Id(t) : null,
            replyToId is { } r ? Id(r) : null,
            body,
            T0.AddMinutes(minute),
            editedAt,
            editedByAdmin,
            deleted ? T0.AddMinutes(minute + 1) : null,
            hidden ? T0.AddMinutes(minute + 1) : null);

    public static CommentThreadRecord Thread(CommentRecord root, params CommentRecord[] replies) => new(root, replies);
}

/// <summary>An in-memory <see cref="ICommentReader"/> holding fixed answers; admin listing is not used by the unit tests.</summary>
internal sealed class FakeCommentReader : ICommentReader
{
    public CommentRecipe? Recipe { get; set; }

    public Dictionary<Guid, CommentRecord> Comments { get; } = [];

    public CommentActivity Activity { get; set; } = new(0, null);

    public CommentThreadPage Page { get; set; } = new([], 0);

    public List<(Guid Author, DateTime Since)> ActivityCalls { get; } = [];

    public List<(Guid RecipeId, int Page, int PageSize)> PageCalls { get; } = [];

    public Task<CommentRecipe?> GetRecipeAsync(Guid recipeId, CancellationToken cancellationToken) =>
        Task.FromResult(Recipe is not null && Recipe.Id == recipeId ? Recipe : null);

    public Task<CommentRecord?> GetAsync(Guid commentId, CancellationToken cancellationToken) =>
        Task.FromResult(Comments.GetValueOrDefault(commentId));

    public Task<CommentThreadPage> GetThreadPageAsync(Guid recipeId, int page, int pageSize, CancellationToken cancellationToken)
    {
        PageCalls.Add((recipeId, page, pageSize));
        return Task.FromResult(Page);
    }

    public Task<CommentActivity> GetAuthorActivityAsync(Guid authorId, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        ActivityCalls.Add((authorId, sinceUtc));
        return Task.FromResult(Activity);
    }

    public Task<AdminCommentPage> ListForAdminAsync(AdminCommentQuery query, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The admin list is covered by the integration tests.");
}

/// <summary>An <see cref="ICommentStore"/> that records the commands the handlers send and stores nothing.</summary>
internal sealed class FakeCommentStore(FakeCommentReader? reader = null) : ICommentStore
{
    public List<NewComment> Added { get; } = [];

    public List<CommentAuthorEdit> Edits { get; } = [];

    public List<CommentAuthorDelete> Deletes { get; } = [];

    public List<CommentModeration> Moderations { get; } = [];

    public List<(Guid UserId, bool Enabled)> EmailPreferences { get; } = [];

    public Task<Guid> AddAsync(NewComment comment, CancellationToken cancellationToken)
    {
        Added.Add(comment);
        var id = Guid.NewGuid();
        reader?.Comments.Add(
            id,
            new CommentRecord(id, comment.RecipeId, comment.AuthorId, "Poster", comment.ThreadId, comment.ReplyToId, comment.Body, comment.CreatedAt, null, false, null, null));
        return Task.FromResult(id);
    }

    public Task EditByAuthorAsync(CommentAuthorEdit command, CancellationToken cancellationToken)
    {
        Edits.Add(command);
        if (reader is not null && reader.Comments.TryGetValue(command.CommentId, out var existing))
        {
            reader.Comments[command.CommentId] = existing with { Body = command.Body, EditedAt = command.At };
        }

        return Task.CompletedTask;
    }

    public Task DeleteByAuthorAsync(CommentAuthorDelete command, CancellationToken cancellationToken)
    {
        Deletes.Add(command);
        return Task.CompletedTask;
    }

    public Task ModerateAsync(CommentModeration command, CancellationToken cancellationToken)
    {
        Moderations.Add(command);
        return Task.CompletedTask;
    }

    public Task SetCommentEmailsAsync(Guid userId, bool enabled, CancellationToken cancellationToken)
    {
        EmailPreferences.Add((userId, enabled));
        return Task.CompletedTask;
    }
}

/// <summary>An <see cref="ICommentRecipientsReader"/> over fixed accounts; it can be made to throw.</summary>
internal sealed class FakeRecipientsReader(params CommentRecipient[] accounts) : ICommentRecipientsReader
{
    public Exception? Throws { get; set; }

    public int Calls { get; private set; }

    public IReadOnlyCollection<Guid>? LastIds { get; private set; }

    public Task<IReadOnlyList<CommentRecipient>> GetAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        Calls++;
        LastIds = userIds;
        if (Throws is not null)
        {
            throw Throws;
        }

        return Task.FromResult<IReadOnlyList<CommentRecipient>>([.. accounts.Where(a => userIds.Contains(a.UserId))]);
    }
}

/// <summary>An <see cref="IEmailSender"/> that keeps what it was asked to send; it can be made to throw.</summary>
internal sealed class RecordingEmailSender : IEmailSender
{
    public List<EmailMessage> Sent { get; } = [];

    public Exception? Throws { get; set; }

    public int Attempts { get; private set; }

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        Attempts++;
        if (Throws is not null)
        {
            throw Throws;
        }

        Sent.Add(message);
        return Task.CompletedTask;
    }
}
