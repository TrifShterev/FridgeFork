namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// The НЦОЗА to Fineli pairs of the carbohydrate method check (nutrition plan section 5.1): the same foods by name, chosen for
/// fibre-rich foods where available carbohydrate and carbohydrate by difference differ by 5 to 15 g. The pairs were fixed by name
/// before the comparison was run. Keyed by source ids (НЦОЗА OrigFdCd, Fineli FOODID).
/// </summary>
internal static class CarbPairs
{
    public static readonly IReadOnlyList<(int Ncpha, string Fineli, string Label)> All =
    [
        (43, "373", "dried beans / common bean, average"),
        (18, "34743", "broad beans / broad bean groats, dry"),
        (303, "399", "lentils / lentils green-brown, dried"),
        (450, "31218", "chick-peas / chick pea, dried"),
        (465, "170", "oat bran"),
        (59, "28905", "wheat flour wholemeal / whole wheat flour"),
        (63, "11030", "rye flour / fine rye flour"),
        (600, "176", "rye grain / rye grain, crushed"),
        (770, "1036", "rye bread / rye bread 51% rye"),
        (769, "11730", "wholemeal (graham) bread / graham roll"),
        (530, "115", "wheat germ"),
        (677, "33070", "dry figs / fig, dried"),
        (17, "379", "almonds"),
        (699, "385", "sesame seeds / sesame seed with hull"),
        (672, "11212", "sunflower seeds"),
        (696, "428", "raisins"),
        (280, "163", "corn flakes"),
        (61, "110", "wheat flour type 500 / wheat flour semi-coarse"),
    ];
}
