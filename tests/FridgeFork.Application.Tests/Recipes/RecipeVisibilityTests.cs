using FridgeFork.Application.Recipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Status = FridgeFork.Domain.Common.TranslationStatus;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>AGENTS.md rule 7: when is a translation shown, and when is a recipe listed at all.</summary>
public sealed class RecipeVisibilityTests
{
    private static Dictionary<Language, Status> Statuses(Status? bg, Status? en, Status? fi)
    {
        var map = new Dictionary<Language, Status>();
        if (bg is { } b)
        {
            map[Language.Bg] = b;
        }

        if (en is { } e)
        {
            map[Language.En] = e;
        }

        if (fi is { } f)
        {
            map[Language.Fi] = f;
        }

        return map;
    }

    [Theory]
    [InlineData(Origin.Catalogue, Status.Source, true)]
    [InlineData(Origin.Catalogue, Status.Reviewed, true)]
    [InlineData(Origin.Catalogue, Status.Draft, false)]
    [InlineData(Origin.Catalogue, Status.Machine, false)]
    [InlineData(Origin.Web, Status.Source, true)]
    [InlineData(Origin.Web, Status.Reviewed, true)]
    [InlineData(Origin.Web, Status.Machine, true)]
    [InlineData(Origin.Web, Status.Draft, false)]
    [InlineData(Origin.User, Status.Source, true)]
    [InlineData(Origin.User, Status.Reviewed, true)]
    [InlineData(Origin.User, Status.Machine, true)]
    [InlineData(Origin.User, Status.Draft, false)]
    public void IsShown_MachineOnlyOnWebAndUserRecipes_DraftNever(Origin origin, Status status, bool expected) =>
        RecipeVisibility.IsShown(origin, status).ShouldBe(expected);

    // ---- catalogue recipes: BG Source + EN Reviewed + FI Reviewed, and Public

    [Theory]
    [InlineData(Status.Source, Status.Reviewed, Status.Reviewed, true)]
    [InlineData(Status.Reviewed, Status.Reviewed, Status.Reviewed, true)]
    [InlineData(Status.Source, Status.Draft, Status.Reviewed, false)]
    [InlineData(Status.Source, Status.Reviewed, Status.Draft, false)]
    [InlineData(Status.Source, Status.Machine, Status.Reviewed, false)]
    [InlineData(Status.Source, Status.Reviewed, Status.Machine, false)]
    [InlineData(Status.Source, Status.Source, Status.Reviewed, false)]
    [InlineData(Status.Draft, Status.Reviewed, Status.Reviewed, false)]
    [InlineData(Status.Machine, Status.Reviewed, Status.Reviewed, false)]
    public void IsListed_Catalogue_NeedsBulgarianAndBothReviewedTranslations(Status bg, Status en, Status fi, bool expected) =>
        RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, Statuses(bg, en, fi)).ShouldBe(expected);

    // ---- catalogue recipes with an English source (Epicurious imports): EN Source, BG and FI Reviewed

    [Theory]
    [InlineData(Status.Reviewed, Status.Source, Status.Reviewed, true)]   // the English source, both others reviewed
    [InlineData(Status.Draft, Status.Source, Status.Reviewed, false)]     // a Bulgarian draft still to review
    [InlineData(Status.Reviewed, Status.Source, Status.Draft, false)]     // a Finnish draft still to review
    [InlineData(Status.Reviewed, Status.Source, Status.Source, false)]    // two source rows: a recipe has one source language
    [InlineData(Status.Machine, Status.Source, Status.Reviewed, false)]   // machine text never lists a catalogue recipe
    [InlineData(Status.Reviewed, Status.Source, Status.Machine, false)]
    [InlineData(Status.Source, Status.Source, Status.Reviewed, false)]    // two source rows (BG and EN)
    public void IsListed_Catalogue_EnglishSource_NeedsBgAndFiReviewed_AndExactlyOneSource(Status bg, Status en, Status fi, bool expected) =>
        RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, Statuses(bg, en, fi)).ShouldBe(expected);

    [Fact]
    public void ServedLanguage_Catalogue_EnglishSource_FallsBackToEnglishWhenFinnishIsNotShown()
    {
        var statuses = Statuses(Status.Draft, Status.Source, Status.Draft);

        RecipeVisibility.ServedLanguage(Origin.Catalogue, statuses, Language.Fi).ShouldBe(Language.En);
    }

    [Fact]
    public void IsListed_Catalogue_MissingATranslationRow_IsNotListed()
    {
        RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, Statuses(Status.Source, Status.Reviewed, null)).ShouldBeFalse();
        RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, Statuses(Status.Source, null, Status.Reviewed)).ShouldBeFalse();
        RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, Statuses(null, Status.Reviewed, Status.Reviewed)).ShouldBeFalse();
        RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, Statuses(null, null, null)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(Origin.Catalogue)]
    [InlineData(Origin.Web)]
    [InlineData(Origin.User)]
    public void IsListed_OnlyPublicRecipesAreListed(Origin origin)
    {
        var allReviewed = Statuses(Status.Source, Status.Reviewed, Status.Reviewed);

        RecipeVisibility.IsListed(origin, Visibility.Public, allReviewed).ShouldBeTrue();
        RecipeVisibility.IsListed(origin, Visibility.Private, allReviewed).ShouldBeFalse();
        RecipeVisibility.IsListed(origin, Visibility.Pending, allReviewed).ShouldBeFalse();
        RecipeVisibility.IsListed(origin, Visibility.Rejected, allReviewed).ShouldBeFalse();
    }

    // ---- web and user recipes: at least one shown translation

    [Theory]
    [InlineData(Origin.Web)]
    [InlineData(Origin.User)]
    public void IsListed_WebAndUser_MachineTranslationsAreEnough(Origin origin)
    {
        RecipeVisibility.IsListed(origin, Visibility.Public, Statuses(Status.Source, null, null)).ShouldBeTrue();
        RecipeVisibility.IsListed(origin, Visibility.Public, Statuses(null, Status.Machine, null)).ShouldBeTrue();
        RecipeVisibility.IsListed(origin, Visibility.Public, Statuses(Status.Source, Status.Machine, Status.Draft)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(Origin.Web)]
    [InlineData(Origin.User)]
    public void IsListed_WebAndUser_NeedAtLeastOneShownTranslation(Origin origin)
    {
        RecipeVisibility.IsListed(origin, Visibility.Public, Statuses(Status.Draft, Status.Draft, Status.Draft)).ShouldBeFalse();
        RecipeVisibility.IsListed(origin, Visibility.Public, Statuses(null, null, null)).ShouldBeFalse();
    }

    [Fact]
    public void IsListed_NullStatuses_Throws() =>
        Should.Throw<ArgumentNullException>(() => RecipeVisibility.IsListed(Origin.Catalogue, Visibility.Public, null!));

    // ---- which language to serve

    [Theory]
    [InlineData(Language.Bg)]
    [InlineData(Language.En)]
    [InlineData(Language.Fi)]
    public void ServedLanguage_TheRequestedOne_WhenItIsShown(Language requested)
    {
        var statuses = Statuses(Status.Source, Status.Reviewed, Status.Reviewed);

        RecipeVisibility.ServedLanguage(Origin.Catalogue, statuses, requested).ShouldBe(requested);
    }

    [Fact]
    public void ServedLanguage_Catalogue_FallsBackToBulgarianWhenTheRequestedOneIsNotShown()
    {
        var statuses = Statuses(Status.Source, Status.Draft, Status.Reviewed);

        RecipeVisibility.ServedLanguage(Origin.Catalogue, statuses, Language.En).ShouldBe(Language.Bg);
    }

    [Fact]
    public void ServedLanguage_Web_MachineTranslationIsServedWhenRequested()
    {
        var statuses = Statuses(Status.Source, Status.Machine, null);

        RecipeVisibility.ServedLanguage(Origin.Web, statuses, Language.En).ShouldBe(Language.En);
    }

    [Fact]
    public void ServedLanguage_Web_FallsBackToTheSourceLanguage_WhenTheRequestedOneIsMissing()
    {
        var statuses = Statuses(Status.Source, Status.Machine, null);

        RecipeVisibility.ServedLanguage(Origin.Web, statuses, Language.Fi).ShouldBe(Language.Bg);
    }

    [Fact]
    public void ServedLanguage_User_FallsBackToTheAuthorsOwnLanguage()
    {
        // A Finnish author: Source is fi, the English machine translation is requested but still a draft.
        var statuses = Statuses(null, Status.Draft, Status.Source);

        RecipeVisibility.ServedLanguage(Origin.User, statuses, Language.En).ShouldBe(Language.Fi);
        RecipeVisibility.ServedLanguage(Origin.User, statuses, Language.Bg).ShouldBe(Language.Fi);
    }

    [Fact]
    public void ServedLanguage_WithoutASourceLanguage_UsesTheFirstShownInBgEnFiOrder()
    {
        var statuses = Statuses(null, Status.Machine, Status.Machine);

        RecipeVisibility.ServedLanguage(Origin.Web, statuses, Language.Bg).ShouldBe(Language.En);
    }

    [Fact]
    public void ServedLanguage_NothingShown_IsNull()
    {
        RecipeVisibility.ServedLanguage(Origin.Web, Statuses(Status.Draft, Status.Draft, null), Language.En).ShouldBeNull();
        RecipeVisibility.ServedLanguage(Origin.Catalogue, Statuses(null, null, null), Language.Bg).ShouldBeNull();
    }

    [Fact]
    public void ServedLanguage_Catalogue_MachineIsNotShown_SoItFallsBack()
    {
        var statuses = Statuses(Status.Source, Status.Machine, Status.Reviewed);

        RecipeVisibility.ServedLanguage(Origin.Catalogue, statuses, Language.En).ShouldBe(Language.Bg);
    }

    [Fact]
    public void ServedLanguage_NullStatuses_Throws() =>
        Should.Throw<ArgumentNullException>(() => { _ = RecipeVisibility.ServedLanguage(Origin.Web, null!, Language.En); });
}
