using FluentValidation.Results;
using FridgeFork.Application.Admin.Comments;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Comments;

/// <summary>FluentValidation rules of the comment requests. Property names are the C# paths; the API camel-cases them.</summary>
public sealed class CommentValidatorTests
{
    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static ValidationResult Post(string body, Guid? replyTo = null) =>
        new PostCommentRequestValidator().Validate(new PostCommentRequest(body, replyTo));

    private static ValidationResult Edit(string body) =>
        new EditCommentRequestValidator().Validate(new EditCommentRequest(body));

    public static TheoryData<string> BadBodies => new()
    {
        "",
        " ",
        "   \n\t  ",
        new string('a', 2001),
        "has a \u0000 NUL",
        "has a \u0007 bell",
        "has a \r carriage return",
        "has a \u007F delete",
        "has a \u0085 next-line control",
        "right-to-left ‮ override",
        "left-to-right mark ‎",
        "right-to-left mark ‏",
        "isolate ⁦ here",
        "embedding ‪ here",
        "arabic letter mark ؜",
    };

    public static TheoryData<string> GoodBodies => new()
    {
        "x",
        new string('a', 2000),
        "line one\nline two",
        "<img src=x onerror=alert(1)> is just text",
        "Български и suomi: päärynä, 🍎",
        new string('я', 2000),
    };

    // ---------------------------------------------------------------- PostCommentRequest

    [Theory]
    [MemberData(nameof(BadBodies))]
    public void Post_BadBody_IsInvalid(string body)
    {
        var result = Post(body);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Body"]);
    }

    [Theory]
    [MemberData(nameof(GoodBodies))]
    public void Post_GoodBody_IsValid(string body) => Post(body).IsValid.ShouldBeTrue();

    [Fact]
    public void Post_NullBody_IsInvalid() =>
        new PostCommentRequestValidator().Validate(new PostCommentRequest(null!, null)).IsValid.ShouldBeFalse();

    [Fact]
    public void Post_Limit_IsTwoThousandCharacters() => Comment_MaxBodyLength().ShouldBe(2000);

    private static int Comment_MaxBodyLength() => FridgeFork.Domain.Comments.Comment.MaxBodyLength;

    [Fact]
    public void Post_EmptyReplyToId_IsInvalid()
    {
        var result = Post("hello", Guid.Empty);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["ReplyToId"]);
    }

    [Fact]
    public void Post_RealReplyToId_IsValid() => Post("hello", Guid.NewGuid()).IsValid.ShouldBeTrue();

    [Fact]
    public void Post_NullReplyToId_IsValid() => Post("hello").IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- EditCommentRequest

    [Theory]
    [MemberData(nameof(BadBodies))]
    public void Edit_BadBody_IsInvalid(string body)
    {
        var result = Edit(body);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Body"]);
    }

    [Theory]
    [MemberData(nameof(GoodBodies))]
    public void Edit_GoodBody_IsValid(string body) => Edit(body).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- commands

    [Fact]
    public void PostCommand_EmptyRecipeId_IsInvalid() =>
        new PostCommentCommandValidator().Validate(new PostCommentCommand(Guid.Empty, new PostCommentRequest("x", null))).IsValid.ShouldBeFalse();

    [Fact]
    public void EditCommand_EmptyCommentId_IsInvalid() =>
        new EditCommentCommandValidator().Validate(new EditCommentCommand(Guid.Empty, new EditCommentRequest("x"))).IsValid.ShouldBeFalse();

    [Fact]
    public void IdCommand_EmptyCommentId_IsInvalid() =>
        new CommentIdCommandValidator().Validate(new CommentIdCommand(Guid.Empty)).IsValid.ShouldBeFalse();

    [Fact]
    public void IdCommand_RealId_IsValid() =>
        new CommentIdCommandValidator().Validate(new CommentIdCommand(Guid.NewGuid())).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- CommentListQuery

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(10_000)]
    public void List_ValidPage_IsValid(int? page) =>
        new CommentListQueryValidator().Validate(new CommentListQuery(Guid.NewGuid(), page)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_001)]
    public void List_InvalidPage_IsInvalid(int page)
    {
        var result = new CommentListQueryValidator().Validate(new CommentListQuery(Guid.NewGuid(), page));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Page"]);
    }

    [Fact]
    public void List_EmptyRecipeId_IsInvalid() =>
        new CommentListQueryValidator().Validate(new CommentListQuery(Guid.Empty, 1)).IsValid.ShouldBeFalse();

    // ---------------------------------------------------------------- AdminCommentListRequest

    private static ValidationResult AdminList(string? q = null, AdminCommentStatus? status = null, int? page = null, int? pageSize = null) =>
        new AdminCommentListRequestValidator().Validate(new AdminCommentListRequest(q, status, page, pageSize));

    [Fact]
    public void AdminList_Defaults_AreValid() => AdminList().IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void AdminList_PageSizeInRange_IsValid(int pageSize) => AdminList(pageSize: pageSize).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-5)]
    public void AdminList_PageSizeOutOfRange_IsInvalid(int pageSize)
    {
        var result = AdminList(pageSize: pageSize);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["PageSize"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100_001)]
    public void AdminList_PageOutOfRange_IsInvalid(int page)
    {
        var result = AdminList(page: page);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Page"]);
    }

    [Fact]
    public void AdminList_SearchOf100Characters_IsValid() => AdminList(q: new string('q', 100)).IsValid.ShouldBeTrue();

    [Fact]
    public void AdminList_SearchOf101Characters_IsInvalid()
    {
        var result = AdminList(q: new string('q', 101));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Q"]);
    }

    [Fact]
    public void AdminList_SearchWithControlCharacters_IsInvalid() => AdminList(q: "a\nb").IsValid.ShouldBeFalse();

    [Theory]
    [InlineData(AdminCommentStatus.All)]
    [InlineData(AdminCommentStatus.Visible)]
    [InlineData(AdminCommentStatus.Hidden)]
    [InlineData(AdminCommentStatus.Deleted)]
    public void AdminList_KnownStatus_IsValid(AdminCommentStatus status) => AdminList(status: status).IsValid.ShouldBeTrue();

    [Fact]
    public void AdminList_UnknownStatus_IsInvalid()
    {
        var result = AdminList(status: (AdminCommentStatus)99);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Status"]);
    }

    // ---------------------------------------------------------------- UpdatePreferencesRequest

    [Fact]
    public void Preferences_NullCommentEmails_IsInvalid()
    {
        var result = new UpdatePreferencesRequestValidator().Validate(new UpdatePreferencesRequest(null));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["CommentEmails"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Preferences_ABoolean_IsValid(bool value) =>
        new UpdatePreferencesRequestValidator().Validate(new UpdatePreferencesRequest(value)).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- capabilities

    [Theory]
    [InlineData(RoleLevel.None, false, false)]
    [InlineData(RoleLevel.User, true, false)]
    [InlineData(RoleLevel.Pro, true, false)]
    [InlineData(RoleLevel.Admin, true, true)]
    [InlineData(RoleLevel.SuperAdmin, true, true)]
    public void Capabilities_CommentRights_FollowTheLadder(RoleLevel level, bool canComment, bool canModerate)
    {
        var capabilities = Capabilities.For(level);

        capabilities.CanComment.ShouldBe(canComment);
        capabilities.CanModerateComments.ShouldBe(canModerate);
    }

    [Fact]
    public void Capabilities_CommentRights_DoNotDependOnTheSavedRecipeCap()
    {
        var capabilities = Capabilities.For(RoleLevel.User, new PlanLimitsOptions { Free = new PlanTierLimits { SavedRecipes = 0 } });

        capabilities.CanComment.ShouldBeTrue();
        capabilities.CanModerateComments.ShouldBeFalse();
    }
}
