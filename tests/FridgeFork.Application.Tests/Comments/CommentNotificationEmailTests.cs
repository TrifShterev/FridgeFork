using FridgeFork.Application.Comments;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Comments;

/// <summary>The comment e-mail: excerpt, link and the three languages.</summary>
public sealed class CommentNotificationEmailTests
{
    private static readonly Guid CommentId = Guid.Parse("12345678-1234-1234-1234-123456789abc");

    // ---------------------------------------------------------------- Excerpt

    [Fact]
    public void Excerpt_ShortText_IsReturnedTrimmed() =>
        CommentNotificationEmail.Excerpt("  hello  ").ShouldBe("hello");

    [Fact]
    public void Excerpt_Exactly200Characters_IsNotCut()
    {
        var text = new string('a', 200);

        CommentNotificationEmail.Excerpt(text).ShouldBe(text);
    }

    [Fact]
    public void Excerpt_201Characters_IsCutTo200_WithAnEllipsis()
    {
        var result = CommentNotificationEmail.Excerpt(new string('a', 201));

        result.ShouldBe(new string('a', 200) + "…");
    }

    [Fact]
    public void Excerpt_NeverSplitsASurrogatePair()
    {
        // 199 letters, then an emoji (a surrogate pair at indexes 199 and 200), then more text.
        var text = new string('a', 199) + "😀" + "tail";

        var result = CommentNotificationEmail.Excerpt(text);

        result.ShouldBe(new string('a', 199) + "…");
        result.Any(char.IsSurrogate).ShouldBeFalse();
    }

    [Fact]
    public void Excerpt_KeepsAWholeSurrogatePairThatEndsExactlyAtTheLimit()
    {
        var text = new string('a', 198) + "😀" + "tail";

        CommentNotificationEmail.Excerpt(text).ShouldBe(new string('a', 198) + "😀" + "…");
    }

    [Fact]
    public void Excerpt_DropsTrailingWhitespaceBeforeTheEllipsis()
    {
        var text = new string('a', 195) + "     " + "tail";

        CommentNotificationEmail.Excerpt(text).ShouldBe(new string('a', 195) + "…");
    }

    // ---------------------------------------------------------------- Link

    [Theory]
    [InlineData(Language.Bg, "bg")]
    [InlineData(Language.En, "en")]
    [InlineData(Language.Fi, "fi")]
    public void Link_IsBaseLanguageRecipesSlugAndCommentAnchor(Language language, string code)
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", language, "apple-pie", CommentId);

        link.AbsoluteUri.ShouldBe($"https://fridgefork.test/{code}/recipes/apple-pie#comment-{CommentId:D}");
    }

    [Fact]
    public void Link_EscapesTheSlug()
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", Language.En, "a b/c", CommentId);

        link.AbsoluteUri.ShouldContain("/en/recipes/a%20b%2Fc#comment-");
    }

    // ---------------------------------------------------------------- Create

    [Theory]
    [InlineData(Language.Bg, CommentNotificationKind.Reply, "Нов отговор на коментара Ви във FridgeFork", "Ann отговори на Ваш коментар:")]
    [InlineData(Language.Bg, CommentNotificationKind.RecipeComment, "Нов коментар на Ваша рецепта във FridgeFork", "Ann коментира Ваша рецепта:")]
    [InlineData(Language.En, CommentNotificationKind.Reply, "New reply to your comment on FridgeFork", "Ann replied to your comment:")]
    [InlineData(Language.En, CommentNotificationKind.RecipeComment, "New comment on your recipe on FridgeFork", "Ann commented on your recipe:")]
    [InlineData(Language.Fi, CommentNotificationKind.Reply, "Uusi vastaus kommenttiisi FridgeForkissa", "Ann vastasi kommenttiisi:")]
    [InlineData(Language.Fi, CommentNotificationKind.RecipeComment, "Uusi kommentti reseptiisi FridgeForkissa", "Ann kommentoi reseptiäsi:")]
    public void Create_UsesTheLanguageAndKind(Language language, CommentNotificationKind kind, string subject, string lead)
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", language, "pie", CommentId);

        var message = CommentNotificationEmail.Create("to@example.test", language, kind, "Ann", "Nice!", link);

        message.To.ShouldBe("to@example.test");
        message.Subject.ShouldBe(subject);
        message.TextBody.ShouldContain(lead);
        message.TextBody.ShouldContain("Nice!");
        message.TextBody.ShouldContain(link.AbsoluteUri);
        message.HtmlBody.ShouldBeNull();
    }

    [Theory]
    [InlineData(Language.Bg, "Потребител")]
    [InlineData(Language.En, "Someone")]
    [InlineData(Language.Fi, "Joku")]
    public void Create_WithoutAPosterName_UsesAGenericOne(Language language, string expected)
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", language, "pie", CommentId);

        CommentNotificationEmail.Create("to@example.test", language, CommentNotificationKind.Reply, null, "x", link)
            .TextBody.ShouldContain(expected);
    }

    [Fact]
    public void Create_PosterNameWithLineBreaks_StaysOnOneLine()
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", Language.En, "pie", CommentId);

        var text = CommentNotificationEmail.Create("to@example.test", Language.En, CommentNotificationKind.Reply, "Ann\r\nBcc: x@y.test", "x", link).TextBody;

        text.ShouldContain("Ann Bcc: x@y.test replied to your comment:");
    }

    [Fact]
    public void Create_LongBody_IsExcerptedInTheMessage()
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", Language.En, "pie", CommentId);

        var text = CommentNotificationEmail.Create("to@example.test", Language.En, CommentNotificationKind.Reply, "Ann", new string('z', 500), link).TextBody;

        text.ShouldContain(new string('z', 200) + "…");
        text.ShouldNotContain(new string('z', 201));
    }

    [Fact]
    public void Create_BodyWithBraces_IsNotTreatedAsAFormatString()
    {
        var link = CommentNotificationEmail.Link("https://fridgefork.test", Language.En, "pie", CommentId);

        var text = CommentNotificationEmail.Create("to@example.test", Language.En, CommentNotificationKind.Reply, "Ann", "{0} {2} {", link).TextBody;

        text.ShouldContain("\"{0} {2} {\"");
    }
}
