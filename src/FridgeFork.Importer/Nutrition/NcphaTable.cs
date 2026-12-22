using System.Globalization;
using System.Text;

namespace FridgeFork.Importer.Nutrition;

/// <summary>One food of the НЦОЗА table: ids, names and the 37 numeric components. A null value was empty in the source.</summary>
internal sealed class NcphaRow
{
    public int Group { get; set; }

    public int Code { get; set; }

    public string NameBg { get; set; } = string.Empty;

    public string NameEn { get; set; } = string.Empty;

    /// <summary>Keyed by <see cref="NcphaTable.ComponentColumns"/> names.</summary>
    public Dictionary<string, decimal?> Values { get; } = new(StringComparer.Ordinal);

    public decimal? this[string column] => Values.TryGetValue(column, out var v) ? v : null;
}

/// <summary>The committed CSV (db/nutrition/ncpha-2021-09.csv): column list, reader and writer.</summary>
internal static class NcphaTable
{
    /// <summary>The 37 numeric columns in source order (x position order in the PDF). Units: % = g per 100 g, mg% = mg per 100 g, ug% = ug per 100 g.</summary>
    public static readonly IReadOnlyList<string> ComponentColumns =
    [
        "Protein_g", "ProteinAnimal_g", "Fat_g", "Nmk_g", "Mnmk_g", "Pnmk_g", "Cholesterol_mg", "Cho_g", "Fibre_g",
        "Na_mg", "K_mg", "Ca_mg", "P_mg", "Mg_mg", "Fe_mg", "FeAnimal_mg", "Cu_mg", "Zn_mg", "Mn_mg",
        "VitA_ugRAE", "VitE_mg", "VitB1_mg", "VitB2_mg", "Niacin_mg", "VitB6_mg", "Folic_ug", "VitB12_ug", "VitC_mg",
        "AddedSugar_g", "AlcoholVol_pct", "Retinol_ug", "BetaCarotene_ug", "Pantothenic_mg", "Biotin_ug", "VitD_ug", "Se_ug", "I_ug",
    ];

    public static IReadOnlyList<string> AllColumns { get; } = ["Group", "Code", "NameBg", "NameEn", .. ComponentColumns];

    public static void Write(string path, IEnumerable<NcphaRow> rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var sb = new StringBuilder();
        sb.Append(string.Join(',', AllColumns)).Append('\n');
        foreach (var row in rows.OrderBy(r => r.Code))
        {
            sb.Append(row.Group.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.Code.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Quote(row.NameBg)).Append(',')
                .Append(Quote(row.NameEn));
            foreach (var column in ComponentColumns)
            {
                sb.Append(',');
                if (row[column] is { } value)
                {
                    sb.Append(value.ToString(CultureInfo.InvariantCulture));
                }
            }

            sb.Append('\n');
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    public static List<NcphaRow> Read(string path)
    {
        var rows = new List<NcphaRow>();
        var lines = ParseCsv(File.ReadAllText(path, Encoding.UTF8));
        if (lines.Count == 0 || !lines[0].SequenceEqual(AllColumns))
        {
            throw new InvalidDataException($"{path}: the header does not match the НЦОЗА CSV columns.");
        }

        for (var i = 1; i < lines.Count; i++)
        {
            var cells = lines[i];
            if (cells.Count == 1 && cells[0].Length == 0)
            {
                continue;
            }

            if (cells.Count != AllColumns.Count)
            {
                throw new InvalidDataException($"{path} line {i + 1}: {cells.Count} cells, expected {AllColumns.Count}.");
            }

            var row = new NcphaRow
            {
                Group = int.Parse(cells[0], CultureInfo.InvariantCulture),
                Code = int.Parse(cells[1], CultureInfo.InvariantCulture),
                NameBg = cells[2],
                NameEn = cells[3],
            };
            for (var c = 0; c < ComponentColumns.Count; c++)
            {
                var text = cells[4 + c];
                row.Values[ComponentColumns[c]] = text.Length == 0
                    ? null
                    : decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string Quote(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    /// <summary>Minimal RFC 4180 reader (quotes, doubled quotes, embedded commas and newlines).</summary>
    internal static List<List<string>> ParseCsv(string text)
    {
        var lines = new List<List<string>>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                cells.Add(cell.ToString());
                cell.Clear();
                lines.Add(cells);
                cells = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        if (cell.Length > 0 || cells.Count > 0)
        {
            cells.Add(cell.ToString());
            lines.Add(cells);
        }

        return lines;
    }
}
