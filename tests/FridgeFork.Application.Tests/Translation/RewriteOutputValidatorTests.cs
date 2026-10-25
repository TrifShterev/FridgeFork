using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using static FridgeFork.Application.Tests.Translation.RewriteTestData;

namespace FridgeFork.Application.Tests.Translation;

public sealed class RewriteOutputValidatorTests
{
    [Fact]
    public void GenuineRewrite_IsAccepted_AndKeepsStepsAndKey()
    {
        var error = RewriteOutputValidator.Check(Source(), GoodRewrite(), out var rewritten);

        error.ShouldBeNull();
        rewritten.ShouldNotBeNull();
        rewritten.Key.ShouldBe(Key);
        rewritten.Steps.Count.ShouldBe(4);
        rewritten.Description.ShouldNotBeNull();
    }

    [Fact]
    public void Rewrite_IsTrimmed()
    {
        var good = GoodRewrite();
        var padded = good with { Title = "  " + good.Title + "  ", Steps = [.. good.Steps.Select(step => $" {step} ")] };

        RewriteOutputValidator.Check(Source(), padded, out var rewritten).ShouldBeNull();

        rewritten!.Title.ShouldBe(good.Title);
        rewritten.Steps.ShouldBe(good.Steps);
    }

    // ---- steps -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void StepCountMismatch_IsRejected(int difference)
    {
        var good = GoodRewrite();
        var steps = difference < 0
            ? good.Steps.Take(good.Steps.Count - 1).ToArray()
            : [.. good.Steps, "Допълнителна стъпка за украса и поднасяне."];

        RewriteOutputValidator.Check(Source(), good with { Steps = steps }, out var rewritten).ShouldNotBeNull();
        rewritten.ShouldBeNull();
    }

    [Fact]
    public void MissingSteps_IsRejected() =>
        Check(Source(), GoodRewrite() with { Steps = null! }).ShouldNotBeNull();

    // ---- numbers ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Печете сместа 25 минути във фурна, нагрята предварително до 180 градуса, докато порумяее.", true)]
    [InlineData("Печете сместа във фурна, нагрята предварително до 180°C, докато порумяее.", false)] // minutes dropped
    [InlineData("Печете сместа 25 минути във фурна, нагрята предварително до оптимална температура.", false)] // 180 dropped
    [InlineData("Печете сместа 30 минути във фурна, нагрята предварително до 180°C, докато порумяее.", false)] // 25 changed
    public void Step_MustKeepEveryNumber(string rewrittenStep, bool accepted)
    {
        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        steps[1] = rewrittenStep;

        (Check(Source(), good with { Steps = steps }) is null).ShouldBe(accepted);
    }

    [Theory]
    [InlineData("Сложете 2 с.л. олио и 1.5 ч.л. сол, а накрая внимателно размесете всичко.", true)] // 1,5 == 1.5
    [InlineData("Сложете 2 с.л. олио и 15 ч.л. сол, а накрая внимателно размесете всичко.", false)]
    [InlineData("Сложете 2 с.л. олио и 1 ч.л. сол, а накрая внимателно размесете всичко.", false)]
    [InlineData("Сложете 2 с.л. олио и сол, а накрая внимателно размесете всичко.", false)]
    public void Step_DecimalCommaAndPointAreTheSameNumber(string rewrittenStep, bool accepted)
    {
        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        steps[2] = rewrittenStep;

        (Check(Source(), good with { Steps = steps }) is null).ShouldBe(accepted);
    }

    [Fact]
    public void Title_MustKeepItsNumbers()
    {
        var source = Source() with { Title = "Салата за 4 порции" };

        Check(source, GoodRewrite() with { Title = "Салата за няколко души" }).ShouldNotBeNull();
        Check(source, GoodRewrite() with { Title = "Салата, достатъчна за 4 души" }).ShouldBeNull();
    }

    [Fact]
    public void Description_MustKeepItsNumbers()
    {
        var source = Source() with { Description = "Готова за 10 минути, стига да имате 3 домата под ръка у дома." };
        var good = GoodRewrite();

        Check(source, good with { Description = "Приготвя се бързо, ако в хладилника има домати за салатата." }).ShouldNotBeNull();
        Check(source, good with { Description = "Бързо ястие: 10 минути работа, а доматите трябва да са 3 на брой." }).ShouldBeNull();
    }

    [Theory]
    [InlineData("180°C", "180")]
    [InlineData("1,5 ч.л.", "1.5")]
    [InlineData("1.5", "1.5")]
    [InlineData("2 с.л. и 10 минути", "2,10")]
    [InlineData("без числа", "")]
    public void Numbers_AreNormalised(string text, string expectedCsv)
    {
        var expected = expectedCsv.Length == 0 ? [] : expectedCsv.Split(',');

        RewriteOutputValidator.Numbers(text).OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(expected.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Numbers_OfNullOrEmpty_AreEmpty()
    {
        RewriteOutputValidator.Numbers(null).ShouldBeEmpty();
        RewriteOutputValidator.Numbers("").ShouldBeEmpty();
    }

    // ---- description -----------------------------------------------------------------------------------------

    [Fact]
    public void NullSourceDescription_MustGiveEmptyDescription_AndComesBackNull()
    {
        var source = SourceWithoutDescription();

        Check(source, GoodRewrite() with { Description = "" }).ShouldBeNull();
        RewriteOutputValidator.Check(source, GoodRewrite() with { Description = "   " }, out var rewritten).ShouldBeNull();
        rewritten!.Description.ShouldBeNull();
    }

    [Fact]
    public void NullSourceDescription_WithInventedDescription_IsRejected() =>
        Check(SourceWithoutDescription(), GoodRewrite()).ShouldNotBeNull();

    [Fact]
    public void NonNullSourceDescription_WithEmptyOutput_IsRejected()
    {
        Check(Source(), GoodRewrite() with { Description = "" }).ShouldNotBeNull();
        Check(Source(), GoodRewrite() with { Description = "  " }).ShouldNotBeNull();
    }

    [Fact]
    public void NullOutputDescription_IsRejected() =>
        Check(Source(), GoodRewrite() with { Description = null! }).ShouldNotBeNull();

    [Fact]
    public void EmptyStringSourceDescription_IsTreatedLikeNull() =>
        Check(Source() with { Description = "" }, GoodRewrite() with { Description = "" }).ShouldBeNull();

    // ---- length bounds ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Expansion_IsBoundedByFactorAndSlack(int overBy, bool accepted)
    {
        var source = Source() with { Title = "Супа" };
        var limit = (source.Title.Length * RewriteLimits.MaxExpansionFactor) + RewriteLimits.ExpansionSlack;
        var title = new string('я', limit + overBy);

        (Check(source, GoodRewrite() with { Title = title }) is null).ShouldBe(accepted);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Expansion_AppliesToSteps(int overBy, bool accepted)
    {
        var source = Source() with { Steps = ["Разбъркайте.", "Сервирайте."] };
        var limit = (source.Steps[0].Length * RewriteLimits.MaxExpansionFactor) + RewriteLimits.ExpansionSlack;
        var output = GoodRewrite() with { Steps = [new string('я', limit + overBy), "Поднесете."] };

        (Check(source, output) is null).ShouldBe(accepted);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Shrink_OfLongSource_IsBounded(int aboveTooShort, bool accepted)
    {
        // The shortest rejected title has (length * MaxShrinkFactor) just below the source length.
        var sourceLength = RewriteLimits.ShrinkCheckMinSourceLength + 1;
        var source = Source() with { Title = new string('б', sourceLength) };
        var longestRejected = (sourceLength - 1) / RewriteLimits.MaxShrinkFactor;
        var title = new string('я', longestRejected + aboveTooShort);

        (longestRejected * RewriteLimits.MaxShrinkFactor).ShouldBeLessThan(sourceLength);
        ((longestRejected + 1) * RewriteLimits.MaxShrinkFactor).ShouldBeGreaterThanOrEqualTo(sourceLength);
        (Check(source, GoodRewrite() with { Title = title }) is null).ShouldBe(accepted);
    }

    [Fact]
    public void Shrink_IsNotChecked_ForSourceAtOrBelowMinimumLength()
    {
        var source = Source() with { Title = new string('б', RewriteLimits.ShrinkCheckMinSourceLength) };

        Check(source, GoodRewrite() with { Title = "я" }).ShouldBeNull();
    }

    // ---- plain text ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData('\u0000')]
    [InlineData('\u0007')]
    [InlineData('\t')]
    [InlineData('\u001B')]
    [InlineData('‮')] // right-to-left override
    [InlineData('‪')]
    [InlineData('⁦')] // isolate
    [InlineData('⁩')]
    [InlineData('‎')]
    [InlineData('‏')]
    [InlineData('؜')]
    public void ControlAndBidiCharacters_AreRejected_InEveryField(char bad)
    {
        var good = GoodRewrite();

        Check(Source(), good with { Title = $"Салата по {bad} шопски" }).ShouldNotBeNull();
        Check(Source(), good with { Description = $"Лека {bad} салата, готова за броени минути, която подхожда на всяко главно блюдо." }).ShouldNotBeNull();

        var steps = good.Steps.ToArray();
        steps[0] = $"В обемна купа {bad} подредете начупени кубчета от краставици и домати.";
        Check(Source(), good with { Steps = steps }).ShouldNotBeNull();
    }

    [Fact]
    public void NewLine_IsAllowedInSteps_ButNotInTitle()
    {
        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        steps[0] = "В обемна купа подредете начупени кубчета\nот краставици и домати.";

        Check(Source(), good with { Steps = steps }).ShouldBeNull();
        Check(Source(), good with { Title = "Салата по\nшопски" }).ShouldNotBeNull();
    }

    [Fact]
    public void EmptyTitleOrStep_IsRejected()
    {
        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        steps[3] = " ";

        Check(Source(), good with { Title = " " }).ShouldNotBeNull();
        Check(Source(), good with { Steps = steps }).ShouldNotBeNull();
    }

    // ---- similarity ------------------------------------------------------------------------------------------

    [Fact]
    public void VerbatimCopy_IsRejected()
    {
        var source = Source();
        var copy = new RewrittenRecipePayload(Key, source.Title, source.Description!, [.. source.Steps]);

        var error = Check(source, copy);

        error.ShouldNotBeNull();
        error.ShouldContain("too close");
    }

    [Fact]
    public void LightParaphrase_OfOneStep_IsRejected()
    {
        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        // One word changed: most word 3-grams are still the source's.
        steps[0] = "Нарежете доматите и краставиците на кубчета и ги сложете в средна купа.";

        var error = Check(Source(), good with { Steps = steps });

        error.ShouldNotBeNull();
        error.ShouldContain("steps[0]");
    }

    [Fact]
    public void LightParaphrase_OfDescription_IsRejected()
    {
        var error = Check(
            Source(),
            GoodRewrite() with { Description = "Свежа лятна салата, която се приготвя за броени минути и върви към всяко главно ястие." });

        error.ShouldNotBeNull();
        error.ShouldContain("description");
    }

    [Fact]
    public void ShortSteps_AreExemptFromFieldOverlap()
    {
        var source = Source();
        var shortStep = source.Steps[3];
        TextOverlap.Words(shortStep).Count.ShouldBeLessThan(RewriteLimits.MinWordsForOverlapCheck);

        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        steps[3] = shortStep; // identical to the source, but too short to measure

        Check(source, good with { Steps = steps }).ShouldBeNull();
    }

    [Fact]
    public void ShortStep_StillMustKeepItsNumbers()
    {
        var source = Source() with { Steps = ["Разбъркайте 2 минути.", .. Source().Steps.Skip(1)] };
        var good = GoodRewrite();
        var steps = good.Steps.ToArray();
        steps[0] = "Размесете.";

        Check(source, good with { Steps = steps }).ShouldNotBeNull();
    }

    [Fact]
    public void RecipeLevelOverlap_AboveLimit_IsRejected_EvenWhenEveryFieldIsWithinTheFieldLimit()
    {
        // Twelve distinct words per step. Changing words 1, 6 and 12 leaves 5 of 10 word 3-grams shared:
        // 50% per field (inside the field limit) and 50% over the whole recipe (above the recipe limit).
        string[] words = ["alfa", "beta", "gama", "delta", "epsilon", "zeta", "eta", "teta", "yota", "kapa", "lamda", "mi"];
        string[] suffixes = ["x", "y", "z"];
        var sourceSteps = suffixes.Select(s => string.Join(' ', words.Select(w => w + s))).ToArray();
        var outputSteps = suffixes.Select(s =>
        {
            var changed = words.Select(w => w + s).ToArray();
            changed[0] = "nova" + s;
            changed[5] = "nova2" + s;
            changed[11] = "nova3" + s;
            return string.Join(' ', changed);
        }).ToArray();
        var source = new RecipeRewriteSource(Key, "Заглавие", null, [], sourceSteps);
        var output = new RewrittenRecipePayload(Key, "Друго заглавие", "", outputSteps);

        for (var i = 0; i < 3; i++)
        {
            TextOverlap.Containment(outputSteps[i], sourceSteps[i], RewriteLimits.MinWordsForOverlapCheck)
                .ShouldBeLessThanOrEqualTo(RewriteLimits.MaxFieldOverlap);
        }

        var error = Check(source, output);

        error.ShouldNotBeNull();
        error.ShouldContain("limit");
        error.ShouldNotContain("steps[");
    }

    [Fact]
    public void RecipeLevelOverlap_BelowLimit_IsAccepted()
    {
        // Changing words 1, 4, 7 and 10 of twelve breaks every word 3-gram.
        string[] words = ["alfa", "beta", "gama", "delta", "epsilon", "zeta", "eta", "teta", "yota", "kapa", "lamda", "mi"];
        var changed = words.ToArray();
        foreach (var index in new[] { 0, 3, 6, 9 })
        {
            changed[index] = "nova" + changed[index];
        }

        var source = new RecipeRewriteSource(Key, "Заглавие", null, [], [string.Join(' ', words)]);
        var output = new RewrittenRecipePayload(Key, "Друго заглавие", "", [string.Join(' ', changed)]);

        Check(source, output).ShouldBeNull();
    }

    [Fact]
    public void TextOverlap_Containment_IsZero_ForTextBelowMinimumWords() =>
        TextOverlap.Containment("едно две три", "едно две три", RewriteLimits.MinWordsForOverlapCheck).ShouldBe(0);

    [Fact]
    public void TextOverlap_Words_IgnorePunctuationAndCase() =>
        TextOverlap.Words("Печете, 25 МИНУТИ!").ShouldBe(["печете", "25", "минути"]);

    // ---- batch pairing ---------------------------------------------------------------------------------------

    [Fact]
    public void Validate_MapsMissingAndDuplicateKeys_AndAcceptsTheRest()
    {
        var sources = new[] { Source("a"), Source("b"), Source("c") };
        var output = new RewriteOutputPayload([GoodRewrite("a"), GoodRewrite("c"), GoodRewrite("c")]);

        var result = RewriteOutputValidator.Validate(sources, output);

        result.Items.Select(r => r.Key).ShouldBe(["a"]);
        result.Failures.Single(f => f.Key == "b").Reason.ShouldBe(AiFailureReason.MissingFromOutput);
        result.Failures.Single(f => f.Key == "c").Reason.ShouldBe(AiFailureReason.DuplicateInOutput);
    }

    [Fact]
    public void Validate_MarksBrokenEntryAsInvalidOutput_WithoutQuotingText()
    {
        var source = Source();
        var copy = new RewrittenRecipePayload(Key, source.Title, source.Description!, [.. source.Steps]);

        var result = RewriteOutputValidator.Validate([source], new RewriteOutputPayload([copy]));

        var failure = result.Failures.ShouldHaveSingleItem();
        failure.Reason.ShouldBe(AiFailureReason.InvalidOutput);
        failure.Language.ShouldBeNull();
        failure.Detail.ShouldNotContain(source.Steps[0]);
    }
}
