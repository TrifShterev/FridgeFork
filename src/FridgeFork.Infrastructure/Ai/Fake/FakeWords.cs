namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>Word splitting for the fake label rules: lower-cased words, matched by their start.</summary>
internal static class FakeWords
{
    public static string[] Of(IEnumerable<string?> texts) =>
        texts.SelectMany(text => (text ?? string.Empty).ToLowerInvariant()
                .Split([' ', ',', ';', '(', ')', '/', '-', '.', ':', '!', '?', '%', '"'], StringSplitOptions.RemoveEmptyEntries))
            .ToArray();

    public static bool AnyStartsWith(string[] words, string[] prefixes) =>
        words.Any(word => prefixes.Any(prefix => word.StartsWith(prefix, StringComparison.Ordinal)));
}
