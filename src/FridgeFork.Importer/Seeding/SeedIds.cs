using System.Security.Cryptography;
using System.Text;

namespace FridgeFork.Importer.Seeding;

/// <summary>Deterministic GUIDs for seeded rows, so tests can reference them across runs and databases.</summary>
public static class SeedIds
{
    public static Guid For(string name) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes("fridgefork-e2e:" + name)));

    public static Guid Product(string key) => For("product:" + key);

    public static Guid Recipe(string slug) => For("recipe:" + slug);

    public static Guid User(string email) => For("user:" + email.ToLowerInvariant());
}
