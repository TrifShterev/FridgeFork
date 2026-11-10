using System.Collections.Concurrent;

namespace FridgeFork.Application.RecipeImages;

/// <summary>A shortlisted photo with its score (0..1).</summary>
/// <param name="Photo">The photo.</param>
/// <param name="Score">The share of the recipe title's weight the photo covers.</param>
public sealed record ScoredPhoto(StockPhoto Photo, double Score);

/// <summary>
/// An in-memory inverted index of the stock photos' title words, used to shortlist photos for a recipe title (pure C#,
/// no I/O, safe to share between threads once built). The score of a photo for a title is its
/// <b>IDF-weighted coverage</b>: the weight of the title's words that the photo's title also has, divided by the weight of
/// all the title's words. A rare word (saffron) counts more than a common one (chicken); a word the catalogue has never
/// seen counts as a rare one, so a title full of unknown words cannot score high. A word that is one letter off a photo
/// word (a typo, "capuccino") counts 0.8. Ties go to the photo with fewer extra words (the more specific one), then to the
/// slug, so the shortlist is deterministic.
/// </summary>
public sealed class PhotoCandidateIndex
{
    /// <summary>A near-miss word (one edit away) counts this much of an exact match.</summary>
    private const double NearMissWeight = 0.8;

    private const int NearMissMinLength = 5;

    private readonly StockPhoto[] _photos;
    private readonly string[][] _tokens;
    private readonly Dictionary<string, int[]> _postings;
    private readonly Dictionary<string, int> _bySlug;
    private readonly string[] _vocabulary;
    private readonly ConcurrentDictionary<string, (string Word, double Weight)[]> _expansions = new(StringComparer.Ordinal);

    private PhotoCandidateIndex(StockPhoto[] photos, string[][] tokens, Dictionary<string, int[]> postings, Dictionary<string, int> bySlug)
    {
        _photos = photos;
        _tokens = tokens;
        _postings = postings;
        _bySlug = bySlug;
        _vocabulary = [.. postings.Keys.Order(StringComparer.Ordinal)];
    }

    /// <summary>An index with no photos.</summary>
    public static PhotoCandidateIndex Empty { get; } = Build([]);

    /// <summary>The number of photos.</summary>
    public int Count => _photos.Length;

    /// <summary>Builds the index. A repeated slug keeps its first photo; a photo whose title has no usable word is kept but never shortlisted.</summary>
    public static PhotoCandidateIndex Build(IEnumerable<StockPhoto> photos)
    {
        ArgumentNullException.ThrowIfNull(photos);
        var kept = new List<StockPhoto>();
        var tokens = new List<string[]>();
        var bySlug = new Dictionary<string, int>(StringComparer.Ordinal);
        var postings = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        foreach (var photo in photos)
        {
            if (photo is null || !bySlug.TryAdd(photo.Slug, kept.Count))
            {
                continue;
            }

            var index = kept.Count;
            kept.Add(photo);
            var words = PhotoTokenizer.Tokens(photo.Title);
            tokens.Add([.. words]);
            foreach (var word in words)
            {
                if (!postings.TryGetValue(word, out var list))
                {
                    list = [];
                    postings[word] = list;
                }

                list.Add(index);
            }
        }

        return new PhotoCandidateIndex(
            [.. kept],
            [.. tokens],
            postings.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal),
            bySlug);
    }

    /// <summary>The photo with this slug (exact match), or null.</summary>
    public StockPhoto? Find(string? slug) =>
        slug is not null && _bySlug.TryGetValue(slug, out var index) ? _photos[index] : null;

    /// <summary>
    /// The best <paramref name="size"/> photos for <paramref name="title"/> whose score is at least
    /// <paramref name="minScore"/>, best first. Empty when the title has no usable word or nothing scores high enough.
    /// </summary>
    public IReadOnlyList<ScoredPhoto> Shortlist(string? title, int size, double minScore)
    {
        if (size <= 0 || _photos.Length == 0)
        {
            return [];
        }

        var words = PhotoTokenizer.Tokens(title);
        if (words.Count == 0)
        {
            return [];
        }

        var total = 0d;
        var weights = new double[words.Count];
        var best = new Dictionary<int, double>[words.Count];
        for (var i = 0; i < words.Count; i++)
        {
            weights[i] = Idf(words[i]);
            total += weights[i];

            var perPhoto = new Dictionary<int, double>();
            foreach (var (word, weight) in Expand(words[i]))
            {
                foreach (var photo in _postings[word])
                {
                    if (!perPhoto.TryGetValue(photo, out var current) || weight > current)
                    {
                        perPhoto[photo] = weight;
                    }
                }
            }

            best[i] = perPhoto;
        }

        var scores = new Dictionary<int, double>();
        for (var i = 0; i < words.Count; i++)
        {
            foreach (var (photo, weight) in best[i])
            {
                scores[photo] = scores.GetValueOrDefault(photo) + (weights[i] * weight);
            }
        }

        // The tolerance keeps a score of exactly the minimum (0.5 by rounding) in.
        return [.. scores
            .Select(s => (Index: s.Key, Score: Math.Min(1d, s.Value / total)))
            .Where(s => s.Score + 1e-9 >= minScore)
            .OrderByDescending(s => s.Score)
            .ThenBy(s => _tokens[s.Index].Length)
            .ThenBy(s => _photos[s.Index].Slug, StringComparer.Ordinal)
            .Take(size)
            .Select(s => new ScoredPhoto(_photos[s.Index], Math.Round(s.Score, 4)))];
    }

    /// <summary>The weight of a word: rarer words weigh more. A word the catalogue lacks weighs as a word seen once.</summary>
    private double Idf(string word)
    {
        var documentFrequency = _postings.TryGetValue(word, out var list) ? list.Length : 0;
        return Math.Log(1d + ((double)_photos.Length / (1 + documentFrequency)));
    }

    /// <summary>The index words a title word can match: itself (1.0) and words one edit away (0.8).</summary>
    private (string Word, double Weight)[] Expand(string word) =>
        _expansions.GetOrAdd(word, w =>
        {
            var result = new List<(string, double)>();
            if (_postings.ContainsKey(w))
            {
                result.Add((w, 1d));
            }

            if (w.Length >= NearMissMinLength)
            {
                foreach (var candidate in _vocabulary)
                {
                    if (candidate.Length >= NearMissMinLength
                        && Math.Abs(candidate.Length - w.Length) <= 1
                        && candidate[0] == w[0]
                        && !string.Equals(candidate, w, StringComparison.Ordinal)
                        && IsOneEditApart(w, candidate))
                    {
                        result.Add((candidate, NearMissWeight));
                    }
                }
            }

            return [.. result];
        });

    /// <summary>True when the words differ by exactly one insertion, deletion or substitution.</summary>
    internal static bool IsOneEditApart(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1)
        {
            return false;
        }

        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        var i = 0;
        while (i < shorter.Length && shorter[i] == longer[i])
        {
            i++;
        }

        if (i == shorter.Length)
        {
            return longer.Length - shorter.Length == 1;
        }

        return shorter.Length == longer.Length
            ? shorter.AsSpan(i + 1).SequenceEqual(longer.AsSpan(i + 1))
            : shorter.AsSpan(i).SequenceEqual(longer.AsSpan(i + 1));
    }
}
