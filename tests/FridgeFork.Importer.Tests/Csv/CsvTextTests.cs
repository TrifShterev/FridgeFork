using FridgeFork.Application.Translation;
using FridgeFork.Importer.Csv;

namespace FridgeFork.Importer.Tests.Csv;

/// <summary>The text helpers of the English CSV source: the Python list literal of the ingredients, and the steps.</summary>
public sealed class CsvTextTests
{
    // ---------------------------------------------------------------- ParsePythonStringList

    [Fact]
    public void ParsePythonStringList_ReadsSingleQuotedItems()
    {
        CsvText.ParsePythonStringList("['2 eggs', '1 cup milk']").ShouldBe(["2 eggs", "1 cup milk"]);
    }

    [Fact]
    public void ParsePythonStringList_MixedQuotes_NeedNoEscaping()
    {
        // An apostrophe inside double quotes, and double quotes inside single quotes.
        CsvText.ParsePythonStringList(@"[""it's"", 'say ""hi""']").ShouldBe(["it's", "say \"hi\""]);
    }

    [Fact]
    public void ParsePythonStringList_EscapedApostrophe_BecomesAPlainApostrophe()
    {
        CsvText.ParsePythonStringList(@"['it\'s', 'don\'t']").ShouldBe(["it's", "don't"]);
    }

    [Fact]
    public void ParsePythonStringList_EscapedDoubleQuoteInsideDoubleQuotes_IsKept()
    {
        CsvText.ParsePythonStringList("[\"b 1\\\" c\", 'x']").ShouldBe(["b 1\" c", "x"]);
    }

    [Fact]
    public void ParsePythonStringList_EscapesNewlineAndUnicode()
    {
        CsvText.ParsePythonStringList(@"['line\none', 'café']").ShouldBe(["line\none", "café"]);
    }

    [Fact]
    public void ParsePythonStringList_EmptyAndSpacedLists()
    {
        CsvText.ParsePythonStringList("[]").ShouldBeEmpty();
        CsvText.ParsePythonStringList("  [ 'a' ,  'b' ]  ").ShouldBe(["a", "b"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a list")]
    [InlineData("{'a'}")]          // a dict, not a list
    [InlineData("[abc]")]          // unquoted item
    [InlineData("['a'")]           // no closing bracket
    [InlineData("['unterminated")] // no closing quote
    [InlineData(@"['\x4']")]       // a \x escape needs two hex digits
    public void ParsePythonStringList_MalformedInput_IsNull(string? text)
    {
        CsvText.ParsePythonStringList(text).ShouldBeNull();
    }

    // ---------------------------------------------------------------- NormalizeSteps

    [Fact]
    public void NormalizeSteps_MoreThanTheLimit_AreMerged_AndNoTextIsLost()
    {
        var lines = Enumerable.Range(1, 50).Select(i => $"Step {i} done.").ToList();

        var steps = CsvText.NormalizeSteps(string.Join('\n', lines));

        steps.Count.ShouldBe(TranslationLimits.MaxSteps);
        string.Join(' ', steps).ShouldBe(string.Join(' ', lines));
    }

    [Fact]
    public void NormalizeSteps_EmptyAndBlankLines_AreDropped()
    {
        CsvText.NormalizeSteps("Mix.\n\n   \nBake.\n").ShouldBe(["Mix.", "Bake."]);
    }

    [Fact]
    public void NormalizeSteps_NoInstructions_IsEmpty()
    {
        CsvText.NormalizeSteps(null).ShouldBeEmpty();
    }

    [Fact]
    public void NormalizeSteps_ALongLine_IsSplitWithinTheStepLimit()
    {
        var steps = CsvText.NormalizeSteps(string.Concat(Enumerable.Repeat("word ", 1000)));

        steps.ShouldNotBeEmpty();
        steps.ShouldAllBe(s => s.Length <= TranslationLimits.MaxStepLength);
    }

    [Fact]
    public void CleanLine_DropsBidiControls_AndTurnsControlCharactersIntoSpaces()
    {
        CsvText.CleanLine("Tom‮ato\tsoup").ShouldBe("Tomato soup");
    }
}
