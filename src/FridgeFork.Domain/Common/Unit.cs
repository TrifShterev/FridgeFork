namespace FridgeFork.Domain.Common;

/// <summary>
/// Units for ingredient and fridge amounts. Bulgarian kitchen measures keep their own units
/// (a "чаена чаша" is not exactly a US cup), so the import loses no precision.
/// Stored by name, so the numeric values may change without a migration.
/// </summary>
public enum Unit
{
    /// <summary>No amount given, e.g. "за пържене" (for frying). Never scaled.</summary>
    Unspecified = 0,

    /// <summary>"на вкус": to taste. Never scaled.</summary>
    ToTaste = 1,

    /// <summary>"щипка": a pinch.</summary>
    Pinch = 2,

    /// <summary>"бр.": a whole item (eggs, onions). Scaled to whole numbers.</summary>
    Piece = 3,

    Gram = 10,
    Kilogram = 11,
    Millilitre = 12,
    Litre = 13,

    /// <summary>"ч.л.": teaspoon (about 5 ml).</summary>
    Teaspoon = 20,

    /// <summary>"с.л.": tablespoon (about 15 ml).</summary>
    Tablespoon = 21,

    /// <summary>"к.л.": coffee spoon (about 2.5 ml).</summary>
    CoffeeSpoon = 22,

    /// <summary>"ч.ч.": Bulgarian teacup (about 200 ml).</summary>
    TeaCup = 23,

    /// <summary>"к.ч.": coffee cup (about 100 ml).</summary>
    CoffeeCup = 24,

    /// <summary>"чаша", "водна чаша": a glass (about 250 ml).</summary>
    Glass = 25,

    /// <summary>"скилидка": a garlic clove.</summary>
    Clove = 30,

    /// <summary>"глава": a head (garlic bulb, onion, cabbage).</summary>
    Head = 31,

    /// <summary>"връзка": a bunch (parsley, dill, spring onions).</summary>
    Bunch = 32,

    /// <summary>"стрък", "клонка": a sprig or stalk.</summary>
    Sprig = 33,

    /// <summary>"лист": a leaf.</summary>
    Leaf = 34,

    /// <summary>"пакет", "пакетче", "опаковка": a packet or sachet.</summary>
    Packet = 40,

    /// <summary>"консерва", "кутия": a can or tin.</summary>
    Can = 41,

    /// <summary>"буркан": a jar.</summary>
    Jar = 42,

    /// <summary>"кубче": a cube (stock cube, sugar cube).</summary>
    Cube = 43,

    /// <summary>"филия", "резен": a slice.</summary>
    Slice = 44,

    /// <summary>"капка": a drop.</summary>
    Drop = 45,

    /// <summary>"шепа": a handful.</summary>
    Handful = 46,

    /// <summary>"бутилка": a bottle.</summary>
    Bottle = 47,
}
