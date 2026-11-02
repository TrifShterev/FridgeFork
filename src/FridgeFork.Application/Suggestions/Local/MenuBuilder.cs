using System.Security.Cryptography;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>A built menu, before mapping to the response.</summary>
/// <param name="MenuId">See <see cref="MenuKey"/>.</param>
/// <param name="Cuisine">The cuisine the menu was built around.</param>
/// <param name="Starter">The starter.</param>
/// <param name="Main">The main course.</param>
/// <param name="Dessert">The dessert.</param>
/// <param name="BorrowedCourses">Courses taken from another cuisine.</param>
public sealed record Menu(
    Guid MenuId,
    string Cuisine,
    RecipeMatch Starter,
    RecipeMatch Main,
    RecipeMatch Dessert,
    IReadOnlyList<Course> BorrowedCourses)
{
    public IEnumerable<RecipeMatch> Courses => [Starter, Main, Dessert];

    public int TotalMinutes => Starter.Recipe.Minutes + Main.Recipe.Minutes + Dessert.Recipe.Minutes;

    public double Coverage
    {
        get
        {
            var required = Courses.Sum(c => c.Recipe.Required.Count);
            return required == 0 ? 0 : (double)Courses.Sum(c => c.MatchedRequired) / required;
        }
    }

    /// <summary>The union of the three recipes' missing products, first occurrence order, no duplicates.</summary>
    public IReadOnlyList<Guid> Missing => [.. Courses.SelectMany(c => c.MissingRequired).Distinct()];
}

/// <summary>
/// Builds Starter + Main + Dessert menus from the best-covered cuisines.
/// <list type="number">
/// <item>Cuisines are ranked by the sum, over Starter, Main and Dessert, of the best score among that cuisine's
/// recipes of the course that use the fridge (a course with none adds 0); ties: more courses covered, then cuisine
/// code. Recipes without a cuisine are never a menu's theme.</item>
/// <item>For each cuisine in that order, each course takes the best-ranked unused recipe of that cuisine; if the
/// cuisine has none left, it borrows the best-ranked unused recipe of that course from any cuisine.</item>
/// <item>Only recipes that use at least one fridge product fill a course, own cuisine or borrowed.</item>
/// <item>No recipe appears in two menus. A cuisine whose menu cannot be completed is skipped and the next one is
/// tried, until <c>count</c> menus are built.</item>
/// </list>
/// </summary>
public sealed class MenuBuilder
{
    private static readonly Course[] MenuCourses = [Course.Starter, Course.Main, Course.Dessert];

    /// <param name="ranked">Every listed recipe scored and ranked (<see cref="MatchingEngine.Rank"/>).</param>
    /// <param name="count">Maximum number of menus.</param>
    /// <param name="exclude">
    /// Recipes that may not be used (those in the menus of earlier rounds). They are removed before anything else, so
    /// the cuisine ranking is computed over the remaining recipes. Null or empty: the round-0 menus.
    /// </param>
    public IReadOnlyList<Menu> Build(IReadOnlyList<RecipeMatch> ranked, int count, IReadOnlySet<Guid>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        if (count <= 0)
        {
            return [];
        }

        if (exclude is { Count: > 0 })
        {
            ranked = [.. ranked.Where(m => !exclude.Contains(m.Recipe.Id))];
        }

        var cuisines = ranked
            .Where(m => m.UsesFridge && m.Recipe.Cuisine is not null && m.Recipe.Course is Course.Starter or Course.Main or Course.Dessert)
            .GroupBy(m => m.Recipe.Cuisine!, StringComparer.Ordinal)
            .Select(g =>
            {
                var bestPerCourse = g.GroupBy(m => m.Recipe.Course!.Value).Select(c => c.Max(m => m.Score)).ToList();
                return (Cuisine: g.Key, Score: bestPerCourse.Sum(), Courses: bestPerCourse.Count);
            })
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Courses)
            .ThenBy(c => c.Cuisine, StringComparer.Ordinal)
            .Select(c => c.Cuisine)
            .ToList();

        var used = new HashSet<Guid>();
        var menus = new List<Menu>(count);
        foreach (var cuisine in cuisines)
        {
            if (menus.Count >= count)
            {
                break;
            }

            var chosen = new Dictionary<Course, RecipeMatch>();
            var borrowed = new List<Course>();
            foreach (var course in MenuCourses)
            {
                var pick = FirstUnused(ranked, used, chosen, course, cuisine);
                if (pick is null)
                {
                    pick = FirstUnused(ranked, used, chosen, course, cuisine: null);
                    if (pick is not null)
                    {
                        borrowed.Add(course);
                    }
                }

                if (pick is null)
                {
                    break;
                }

                chosen[course] = pick;
            }

            if (chosen.Count != MenuCourses.Length || borrowed.Count == MenuCourses.Length)
            {
                continue;
            }

            var starter = chosen[Course.Starter];
            var main = chosen[Course.Main];
            var dessert = chosen[Course.Dessert];
            foreach (var match in chosen.Values)
            {
                used.Add(match.Recipe.Id);
            }

            menus.Add(new Menu(MenuKey.From(starter.Recipe.Id, main.Recipe.Id, dessert.Recipe.Id), cuisine, starter, main, dessert, borrowed));
        }

        return menus;
    }

    private static RecipeMatch? FirstUnused(
        IReadOnlyList<RecipeMatch> ranked,
        HashSet<Guid> used,
        Dictionary<Course, RecipeMatch> chosen,
        Course course,
        string? cuisine)
    {
        foreach (var match in ranked)
        {
            // A menu never contains a recipe that uses no fridge product (own cuisine or borrowed course).
            if (match.UsesFridge
                && match.Recipe.Course == course
                && (cuisine is null || string.Equals(match.Recipe.Cuisine, cuisine, StringComparison.Ordinal))
                && !used.Contains(match.Recipe.Id)
                && !chosen.Values.Any(c => c.Recipe.Id == match.Recipe.Id))
            {
                return match;
            }
        }

        return null;
    }
}

/// <summary>
/// The deterministic menu id: the first 16 bytes of SHA-256 over the starter, main and dessert ids (in that order,
/// 16 bytes each, <see cref="Guid.TryWriteBytes(Span{byte})"/> layout), stamped as an RFC 9562 version-8 UUID.
/// The same three dishes always give the same id, so saving a menu is an idempotent PUT.
/// </summary>
public static class MenuKey
{
    public static Guid From(Guid starterId, Guid mainId, Guid dessertId)
    {
        Span<byte> input = stackalloc byte[48];
        starterId.TryWriteBytes(input[..16]);
        mainId.TryWriteBytes(input[16..32]);
        dessertId.TryWriteBytes(input[32..]);

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);

        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // version 8 (big-endian layout: byte 6 high nibble)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 9562 variant
        return new Guid(bytes, bigEndian: true);
    }
}
