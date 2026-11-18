using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Vision;

/// <summary>
/// Checks the vision model's answer. The answer must match the strict schema (<see cref="FridgeVisionPrompts.Schema"/>);
/// after that, every item is cleaned or dropped:
/// <list type="bullet">
/// <item>at most <see cref="MaxItems"/> items are kept (the rest are dropped);</item>
/// <item>a name is trimmed, space-collapsed and lower-cased, and must be <see cref="MinNameLength"/> to <see cref="MaxNameLength"/>
/// characters of Unicode letters, spaces, hyphens and apostrophes. Digits, other punctuation, units (g, kg, ml, l, ...),
/// date words and the trademark signs drop the item;</item>
/// <item><c>visible_count</c> is clamped to 0 to 20;</item>
/// <item>duplicate names are merged, the highest confidence winning;</item>
/// <item>items win: a non-empty cleaned list with photo_issue no_food_visible is kept and reported as Ok; only an empty list yields NotFood.</item>
/// </list>
/// Pure and thread-safe.
/// </summary>
public static partial class FridgeVisionResultValidator
{
    public const int MaxItems = 40;
    public const int MinNameLength = 2;
    public const int MaxNameLength = 60;
    public const int MaxVisibleCount = 20;

    private static readonly HashSet<string> UnitWords = new(StringComparer.Ordinal)
    {
        "g", "gr", "kg", "mg", "ml", "l", "cl", "dl", "oz", "lb", "lbs", "pcs", "pc",
    };

    private static readonly HashSet<string> DateWords = new(StringComparer.Ordinal)
    {
        "exp", "expiry", "expires", "expiration", "bbd", "mfg",
    };

    /// <summary>The accepted answer, or false with a short reason when the JSON is not schema-valid.</summary>
    public static bool TryValidate(
        string? json,
        [NotNullWhen(true)] out ValidatedVision? result,
        [NotNullWhen(false)] out string? error)
    {
        result = null;
        error = AiSchemaValidator.Validate(json, FridgeVisionPrompts.Schema);
        if (error is not null)
        {
            return false;
        }

        if (!AiJson.TryDeserialize<VisionOutputPayload>(json, out var payload, out error))
        {
            return false;
        }

        if (!TryQuality(payload.PhotoIssue, out var quality))
        {
            error = "photo_issue is not one of the allowed codes.";
            return false;
        }

        var best = new Dictionary<string, VisionItem>(StringComparer.Ordinal);
        var order = new List<string>();
        var dropped = 0;
        {
            foreach (var raw in payload.Items.Take(MaxItems))
            {
                var item = ToItem(raw);
                if (item is null)
                {
                    dropped++;
                    continue;
                }

                if (!best.TryGetValue(item.Name, out var existing))
                {
                    best[item.Name] = item;
                    order.Add(item.Name);
                }
                else if (item.Confidence < existing.Confidence)
                {
                    // The enum is ordered High (0) to Low (2): a smaller value is a higher confidence.
                    best[item.Name] = item;
                }
            }

            dropped += Math.Max(0, payload.Items.Count - MaxItems);
        }

        // Items win: a non-empty cleaned list is kept even when the model said no_food_visible (it often lists first, then misjudges).
        var items = order.Select(name => best[name]).ToArray();
        if (items.Length > 0 && quality == ScanImageQuality.NotFood)
        {
            quality = ScanImageQuality.Ok;
        }

        result = new ValidatedVision(quality, items, dropped);
        return true;
    }

    /// <summary>The cleaned name (lower case, valid characters and length), or null when the name must be dropped.</summary>
    public static string? CleanName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = Whitespace().Replace(raw.Trim(), " ");
        if (text.IndexOfAny(['®', '™', '©']) >= 0)
        {
            return null;
        }

        var name = text.ToLowerInvariant();
        if (name.Length < MinNameLength || name.Length > MaxNameLength || !AllowedName().IsMatch(name))
        {
            return null;
        }

        foreach (var word in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (UnitWords.Contains(word) || DateWords.Contains(word))
            {
                return null;
            }
        }

        return name;
    }

    private static VisionItem? ToItem(VisionItemPayload raw)
    {
        var name = CleanName(raw.Name);
        if (name is null
            || !TryCategory(raw.Category, out var category)
            || !TryConfidence(raw.Confidence, out var confidence)
            || !TryEvidence(raw.Evidence, out var evidence))
        {
            return null;
        }

        return new VisionItem(name, category, confidence, evidence, (int)Math.Clamp(raw.VisibleCount, 0, MaxVisibleCount));
    }


    private static bool TryQuality(string code, out ScanImageQuality value)
    {
        (var ok, value) = code switch
        {
            "none" => (true, ScanImageQuality.Ok),
            "blurry" => (true, ScanImageQuality.Blurry),
            "too_dark" => (true, ScanImageQuality.TooDark),
            "no_food_visible" => (true, ScanImageQuality.NotFood),
            "partly_visible" => (true, ScanImageQuality.PartlyVisible),
            _ => (false, default),
        };
        return ok;
    }

    private static bool TryCategory(string code, out VisionCategory value)
    {
        (var ok, value) = code switch
        {
            "dairy_and_eggs" => (true, VisionCategory.DairyAndEggs),
            "vegetables" => (true, VisionCategory.Vegetables),
            "fruit" => (true, VisionCategory.Fruit),
            "meat_and_fish" => (true, VisionCategory.MeatAndFish),
            "pantry" => (true, VisionCategory.Pantry),
            "drinks" => (true, VisionCategory.Drinks),
            "other" => (true, VisionCategory.Other),
            _ => (false, default),
        };
        return ok;
    }

    private static bool TryConfidence(string code, out DetectionConfidence value)
    {
        (var ok, value) = code switch
        {
            "high" => (true, DetectionConfidence.High),
            "medium" => (true, DetectionConfidence.Medium),
            "low" => (true, DetectionConfidence.Low),
            _ => (false, default),
        };
        return ok;
    }

    private static bool TryEvidence(string code, out VisionEvidence value)
    {
        (var ok, value) = code switch
        {
            "item_visible" => (true, VisionEvidence.ItemVisible),
            "label_readable" => (true, VisionEvidence.LabelReadable),
            "partly_hidden" => (true, VisionEvidence.PartlyHidden),
            "packaging_only" => (true, VisionEvidence.PackagingOnly),
            _ => (false, default),
        };
        return ok;
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    // Unicode letters (with combining marks), single spaces, hyphens and apostrophes; starts and ends with a letter.
    [GeneratedRegex(@"\A\p{L}[\p{L}\p{M} '’\-]*\p{L}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedName();
}

/// <summary>A schema-valid, cleaned answer. <c>Dropped</c> counts items removed (bad name, extra beyond 40).</summary>
public sealed record ValidatedVision(ScanImageQuality ImageQuality, IReadOnlyList<VisionItem> Items, int Dropped);
