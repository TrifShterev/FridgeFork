using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Importer.Pipeline;

/// <summary>The reviewed shop-hint file (db/catalogue/shop-hints.json): header plus one entry per product, keyed by Product.ExternalId.</summary>
internal sealed record ShopHintFile(ShopHintFileHeader Header, List<ShopHintProduct> Products);

internal sealed record ShopHintFileHeader(
    int FormatVersion,
    DateTime ExportedAtUtc,
    string Note,
    ShopHintFileCounts Counts);

internal sealed record ShopHintFileCounts(int Products, int Names, int Terms, int Packs);

/// <summary>One product. Dictionaries are keyed by language code (bg, en, fi) and sorted on write. Absent = nothing to apply.</summary>
internal sealed record ShopHintProduct(
    string ExternalId,
    SortedDictionary<string, string>? Names,
    SortedDictionary<string, string>? Terms,
    ShopHintPack? Pack,
    SortedDictionary<string, string[]>? Synonyms = null);

internal sealed record ShopHintPack(decimal Amount, string Unit);

/// <summary>A product with its translations as read from the database (plain data, no EF).</summary>
internal sealed record ShopHintSourceProduct(
    string ExternalId,
    bool NameEditedPerAudit,
    Quantity? TypicalPack,
    ShopHintStatus? TypicalPackStatus,
    IReadOnlyList<ShopHintSourceTranslation> Translations);

internal sealed record ShopHintSourceTranslation(
    Language Lang,
    string Name,
    TranslationStatus Status,
    string? ShopSearchTerm,
    ShopHintStatus? ShopSearchTermStatus,
    IReadOnlyList<string>? Synonyms = null);

/// <summary>Pure mapping, serialization and apply rules. No database access.</summary>
internal static class ShopHintTransfer
{
    public const int FormatVersion = 1;

    public const string HeaderNote =
        "Reviewed shop hints. A product is included when it has a Reviewed term or Reviewed pack, or an admin edited its names "
        + "(audit action products.names-updated). For included products every name with status Reviewed or Source is exported; "
        + "terms and packs only when Reviewed (Draft is never exported). Synonyms are exported per language when non-empty and imported as the exact list. Keyed by Product.ExternalId.";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Trimmed, non-empty, de-duplicated case-insensitively (first spelling wins), order kept.</summary>
    public static string[] CleanSynonyms(IEnumerable<string>? list)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return (list ?? []).Select(s => s?.Trim() ?? "").Where(s => s.Length > 0 && seen.Add(s)).ToArray();
    }

    public static string Code(Language lang) => lang.ToString().ToLowerInvariant();

    /// <summary>Builds the file from source rows: sorted by ExternalId (ordinal), included per the rule in <see cref="HeaderNote"/>.</summary>
    public static ShopHintFile Build(IEnumerable<ShopHintSourceProduct> source, DateTime exportedAtUtc)
    {
        var products = new List<ShopHintProduct>();
        foreach (var p in source.OrderBy(p => p.ExternalId, StringComparer.Ordinal))
        {
            var terms = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var t in p.Translations.Where(t => t.ShopSearchTermStatus == ShopHintStatus.Reviewed && !string.IsNullOrWhiteSpace(t.ShopSearchTerm)))
            {
                terms[Code(t.Lang)] = t.ShopSearchTerm!;
            }

            ShopHintPack? pack = p.TypicalPackStatus == ShopHintStatus.Reviewed && p.TypicalPack is { Amount: { } amount, AmountMax: null } q
                ? new ShopHintPack(amount / 1.0000000000000000000000000000m, q.Unit.ToString())
                : null;

            if (terms.Count == 0 && pack is null && !p.NameEditedPerAudit)
            {
                continue;
            }

            var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var t in p.Translations.Where(t => t.Status is TranslationStatus.Reviewed or TranslationStatus.Source))
            {
                names[Code(t.Lang)] = t.Name;
            }

            var synonyms = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var t in p.Translations)
            {
                var list = CleanSynonyms(t.Synonyms);
                if (list.Length > 0)
                {
                    synonyms[Code(t.Lang)] = list;
                }
            }

            products.Add(new ShopHintProduct(p.ExternalId, names.Count > 0 ? names : null, terms.Count > 0 ? terms : null, pack, synonyms.Count > 0 ? synonyms : null));
        }

        var counts = new ShopHintFileCounts(
            products.Count,
            products.Sum(p => p.Names?.Count ?? 0),
            products.Sum(p => p.Terms?.Count ?? 0),
            products.Count(p => p.Pack is not null));
        return new ShopHintFile(new ShopHintFileHeader(FormatVersion, exportedAtUtc, HeaderNote, counts), products);
    }

    /// <summary>UTF-8 without BOM, indented, LF line ends, trailing newline.</summary>
    public static byte[] Serialize(ShopHintFile file)
    {
        var text = JsonSerializer.Serialize(file, Json).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        return new UTF8Encoding(false).GetBytes(text);
    }

    public static ShopHintFile Deserialize(ReadOnlySpan<byte> utf8)
    {
        var file = JsonSerializer.Deserialize<ShopHintFile>(utf8, Json) ?? throw new InvalidDataException("Empty shop-hints file.");
        if (file.Header.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported shop-hints format version {file.Header.FormatVersion} (expected {FormatVersion}).");
        }

        return file;
    }

    public static bool TryParseLang(string code, out Language lang) =>
        Enum.TryParse(code, ignoreCase: true, out lang) && Enum.IsDefined(lang);

    /// <summary>
    /// Applies one file entry to a product's translations (already loaded and tracked). New translation rows are added to
    /// <paramref name="product"/>.Translations. Returns what changed. Values absent from the entry are never touched.
    /// </summary>
    public static ShopHintApplyResult Apply(Product product, ShopHintProduct entry, DateTime nowUtc)
    {
        int names = 0, terms = 0, packs = 0, synonymsChanged = 0;

        foreach (var (code, name) in entry.Names ?? [])
        {
            if (!TryParseLang(code, out var lang) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var row = product.Translations.FirstOrDefault(t => t.Lang == lang);
            if (row is null)
            {
                product.Translations.Add(new ProductTranslation
                {
                    ProductId = product.Id,
                    Lang = lang,
                    Name = name,
                    Synonyms = [],
                    Status = TranslationStatus.Reviewed,
                    UpdatedAt = nowUtc,
                });
                names++;
                continue;
            }

            var newStatus = row.Status == TranslationStatus.Source ? TranslationStatus.Source : TranslationStatus.Reviewed;
            if (row.Name != name || row.Status != newStatus)
            {
                row.Name = name;
                row.Status = newStatus;
                row.UpdatedAt = nowUtc;
                names++;
            }
        }

        foreach (var (code, term) in entry.Terms ?? [])
        {
            if (!TryParseLang(code, out var lang) || string.IsNullOrWhiteSpace(term))
            {
                continue;
            }

            var row = product.Translations.FirstOrDefault(t => t.Lang == lang);
            if (row is null)
            {
                continue; // no translation row to hang the term on; counted by the caller as unchanged
            }

            if (row.ShopSearchTerm != term || row.ShopSearchTermStatus != ShopHintStatus.Reviewed)
            {
                row.ShopSearchTerm = term;
                row.ShopSearchTermStatus = ShopHintStatus.Reviewed;
                terms++;
            }
        }

        foreach (var (code, list) in entry.Synonyms ?? [])
        {
            if (!TryParseLang(code, out var lang))
            {
                continue;
            }

            var row = product.Translations.FirstOrDefault(t => t.Lang == lang);
            if (row is null)
            {
                continue; // a translation row needs a name; the names entry above creates it when the file has one
            }

            var wanted = CleanSynonyms(list);
            if (!row.Synonyms.SequenceEqual(wanted, StringComparer.Ordinal))
            {
                row.Synonyms = [.. wanted];
                row.UpdatedAt = nowUtc;
                synonymsChanged++;
            }
        }

        if (entry.Pack is { } pack && Enum.TryParse<Unit>(pack.Unit, ignoreCase: true, out var unit) && Enum.IsDefined(unit) && pack.Amount > 0)
        {
            var wanted = Quantity.Of(pack.Amount, unit);
            if (product.TypicalPack != wanted || product.TypicalPackStatus != ShopHintStatus.Reviewed)
            {
                product.TypicalPack = wanted;
                product.TypicalPackStatus = ShopHintStatus.Reviewed;
                packs++;
            }
        }

        return new ShopHintApplyResult(names, terms, packs, synonymsChanged);
    }
}

internal readonly record struct ShopHintApplyResult(int Names, int Terms, int Packs, int Synonyms = 0)
{
    public bool Changed => Names + Terms + Packs + Synonyms > 0;
}

/// <summary>Counts of an import-shop-hints run.</summary>
internal sealed class ShopHintImportSummary
{
    public int Matched;
    public int Unknown;
    public int Unchanged;
    public int NamesChanged;
    public int TermsSet;
    public int PacksSet;
    public int SynonymsChanged;
    public List<string> UnknownIds { get; } = [];

    public void Print(TextWriter w, bool dryRun)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Shop hints {(dryRun ? "(dry run, nothing written)" : "imported")}: matched {Matched:N0}, unknown ExternalIds {Unknown:N0}, names changed {NamesChanged:N0}, terms set {TermsSet:N0}, packs set {PacksSet:N0}, synonym lists changed {SynonymsChanged:N0}, unchanged products {Unchanged:N0}."));
        foreach (var id in UnknownIds.Take(20))
        {
            w.WriteLine($"  unknown ExternalId (skipped): {id}");
        }

        if (UnknownIds.Count > 20)
        {
            w.WriteLine($"  ... and {UnknownIds.Count - 20:N0} more.");
        }
    }
}
