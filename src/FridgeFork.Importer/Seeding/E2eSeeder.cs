using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Importer.Seeding;

/// <summary>Obviously-test defaults of the e2e profile. Not secrets; overridable with options.</summary>
internal sealed record SeedOptions(
    string Target,
    string AdminEmail = "admin@e2e.fridgefork.test",
    string AdminPassword = "E2e-Admin-Passw0rd!",
    string AdminTotpKey = "FRIDGEFORKE2ETESTKEY234567ABCDEF",
    string UserEmail = "user@e2e.fridgefork.test",
    string UserPassword = "E2e-User-Passw0rd!",
    bool Reset = false,
    string User2Email = "user2@e2e.fridgefork.test",
    string User2Password = "E2e-User2-Passw0rd!",
    string SuperAdminEmail = "superadmin@e2e.fridgefork.test",
    string SuperAdminPassword = "E2e-SuperAdmin-Passw0rd!",
    string SuperAdminTotpKey = "FRIDGEFORKE2ESUPERKEY234567ABCDE",
    string ProEmail = "pro@e2e.fridgefork.test",
    string ProPassword = "E2e-Pro-Passw0rd!",
    string PremiumEmail = "premium@e2e.fridgefork.test",
    string PremiumPassword = "E2e-Premium-Passw0rd!");

internal sealed record SeedResult(
    int ProductsInserted, int ProductsUpdated, int ProductsUnchanged,
    int RecipesInserted, int RecipesUpdated, int RecipesUnchanged,
    int UsersChanged)
{
    public int Changes => ProductsInserted + ProductsUpdated + RecipesInserted + RecipesUpdated + UsersChanged;
}

/// <summary>
/// Writes the e2e profile into a FridgeFork database: products, ~40 catalogue recipes, and the test admin and user.
/// Idempotent: products and recipes are keyed by ExternalId ("e2e:&lt;key&gt;"), recipes carry a content stamp in
/// <c>SourceHash</c>, and a second run changes nothing. Reviewer actions on seeded recipes are kept unless
/// <see cref="SeedOptions.Reset"/> is set, which restores every seeded recipe to its seed state and empties the seeded
/// users' shopping lists.
/// </summary>
internal static class E2eSeeder
{
    public const string ExternalPrefix = "e2e:";
    private const string StampPrefix = "e2e1:";
    private static readonly DateTime SeedTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static async Task<SeedResult> RunAsync(SeedOptions options, TextWriter log, CancellationToken ct)
    {
        await using var provider = IdentitySupport.Build(options.Target);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FridgeForkDbContext>();

        if (!await db.Database.CanConnectAsync(ct))
        {
            throw new InvalidOperationException("Cannot connect to the target database. Create it and apply migrations first.");
        }

        var usersChanged = await SeedUsersAsync(scope.ServiceProvider, options, ct);
        var adminId = SeedIds.User(options.AdminEmail);

        // The e2e accounts have accepted the current legal documents, so the re-accept gate never blocks them.
        var consentsAdded = await SeedConsentsAsync(db, options, ct);
        if (consentsAdded > 0)
        {
            log.WriteLine($"consents: {consentsAdded} row(s) added at {LegalDocuments.CurrentVersion}");
        }

        // Every run empties the spin ledger of the e2e accounts, so Free-limit spin specs are repeatable.
        var e2eUserIds = new[] { options.AdminEmail, options.UserEmail, options.User2Email, options.SuperAdminEmail, options.ProEmail, options.PremiumEmail }
            .Select(SeedIds.User).ToList();
        var spinsCleared = await db.SpinUses.Where(s => e2eUserIds.Contains(s.UserId)).ExecuteDeleteAsync(ct);
        if (spinsCleared > 0)
        {
            log.WriteLine($"spin ledger: {spinsCleared} row(s) cleared");
        }

        if (options.Reset)
        {
            // The reset replaces every seeded recipe, which drops their shopping-list source lines (cascade) and would
            // leave their items without a source. Clear the seeded users' lists instead, back to the seed state.
            var userId = SeedIds.User(options.UserEmail);
            var user2Id = SeedIds.User(options.User2Email);
            var superAdminId = SeedIds.User(options.SuperAdminEmail);
            var cleared = await db.ShoppingListItems
                .Where(i => i.UserId == adminId || i.UserId == userId || i.UserId == user2Id || i.UserId == superAdminId)
                .ExecuteDeleteAsync(ct);
            await db.ShoppingListRecipes
                .Where(r => r.UserId == adminId || r.UserId == userId || r.UserId == user2Id || r.UserId == superAdminId)
                .ExecuteDeleteAsync(ct);
            if (cleared > 0)
            {
                log.WriteLine($"shopping lists: {cleared} item(s) cleared");
            }
        }

        var (pIns, pUpd, pSame, productIds) = await SeedProductsAsync(db, ct);
        var (rIns, rUpd, rSame) = await SeedRecipesAsync(db, productIds, adminId, options.Reset, ct);

        var result = new SeedResult(pIns, pUpd, pSame, rIns, rUpd, rSame, usersChanged);
        log.WriteLine($"products: {pIns} inserted, {pUpd} updated, {pSame} unchanged");
        log.WriteLine($"recipes:  {rIns} inserted, {rUpd} updated, {rSame} unchanged");
        log.WriteLine($"users:    {usersChanged} created or updated");
        return result;
    }

    // ------------------------------------------------------------------ users
    private static async Task<int> SeedUsersAsync(IServiceProvider sp, SeedOptions options, CancellationToken ct)
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = sp.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        await IdentitySupport.EnsureRolesAsync(roles);

        var keyStore = (IUserAuthenticatorKeyStore<ApplicationUser>)sp.GetRequiredService<IUserStore<ApplicationUser>>();
        var changed = 0;
        changed += await EnsureUserAsync(users, keyStore, options.AdminEmail, options.AdminPassword, "E2E Admin", Roles.StoredRolesFor(RoleLevel.Admin), options.AdminTotpKey, ct);
        changed += await EnsureUserAsync(users, keyStore, options.SuperAdminEmail, options.SuperAdminPassword, "E2E Super Admin", Roles.StoredRolesFor(RoleLevel.SuperAdmin), options.SuperAdminTotpKey, ct);
        changed += await EnsureUserAsync(users, keyStore, options.UserEmail, options.UserPassword, "E2E User", Roles.StoredRolesFor(RoleLevel.User), null, ct);
        changed += await EnsureUserAsync(users, keyStore, options.User2Email, options.User2Password, "E2E User Two", Roles.StoredRolesFor(RoleLevel.User), null, ct);
        // Pro and Premium without an expiry (ProExpiresAt stays null).
        changed += await EnsureUserAsync(users, keyStore, options.ProEmail, options.ProPassword, "E2E Pro", Roles.StoredRolesFor(RoleLevel.Pro), null, ct);
        changed += await EnsureUserAsync(users, keyStore, options.PremiumEmail, options.PremiumPassword, "E2E Premium", Roles.StoredRolesFor(RoleLevel.Premium), null, ct);
        return changed;
    }

    private static async Task<int> EnsureUserAsync(
        UserManager<ApplicationUser> users, IUserAuthenticatorKeyStore<ApplicationUser> store, string email, string password, string displayName, IReadOnlyList<string> roleNames, string? totpKey, CancellationToken ct)
    {
        var changed = false;
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                Id = SeedIds.User(email),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = displayName,
                PreferredLanguage = Language.En,
                CreatedAt = DateTime.UtcNow,
            };
            IdentitySupport.Throw(await users.CreateAsync(user, password), "create user " + email);
            changed = true;
        }
        else
        {
            if (!user.EmailConfirmed || user.DisplayName != displayName || user.LockoutEnd is not null || user.AccessFailedCount != 0
                || user.FailedLoginWindowStartedAt is not null || user.DeletedAt is not null || user.DeletedBy is not null)
            {
                user.DeletedAt = null;
                user.DeletedBy = null;
                user.EmailConfirmed = true;
                user.DisplayName = displayName;
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                user.FailedLoginWindowStartedAt = null;
                IdentitySupport.Throw(await users.UpdateAsync(user), "update user " + email);
                changed = true;
            }

            if (!await users.CheckPasswordAsync(user, password))
            {
                if (await users.HasPasswordAsync(user))
                {
                    IdentitySupport.Throw(await users.RemovePasswordAsync(user), "reset password of " + email);
                }

                IdentitySupport.Throw(await users.AddPasswordAsync(user, password), "set password of " + email);
                changed = true;
            }
        }

        foreach (var role in roleNames)
        {
            if (!await users.IsInRoleAsync(user, role))
            {
                IdentitySupport.Throw(await users.AddToRoleAsync(user, role), "add role " + role);
                changed = true;
            }
        }

        if (totpKey is not null)
        {
            // Known, enrolled authenticator key stored exactly where Identity keeps it (AspNetUserTokens).
            if (await users.GetAuthenticatorKeyAsync(user) != totpKey)
            {
                await store.SetAuthenticatorKeyAsync(user, totpKey, ct);
                IdentitySupport.Throw(await users.UpdateAsync(user), "store authenticator key");
                changed = true;
            }

            if (!await users.GetTwoFactorEnabledAsync(user))
            {
                IdentitySupport.Throw(await users.SetTwoFactorEnabledAsync(user, true), "enable 2FA");
                changed = true;
            }
        }

        return changed ? 1 : 0;
    }

    private static async Task<int> SeedConsentsAsync(FridgeForkDbContext db, SeedOptions options, CancellationToken ct)
    {
        var userIds = new[] { options.AdminEmail, options.SuperAdminEmail, options.UserEmail, options.User2Email, options.ProEmail, options.PremiumEmail }
            .Select(SeedIds.User).ToList();
        var have = await db.UserConsents
            .Where(c => userIds.Contains(c.UserId) && c.DocumentVersion == LegalDocuments.CurrentVersion)
            .Select(c => new { c.UserId, c.Kind })
            .ToListAsync(ct);
        var present = have.Select(h => (h.UserId, h.Kind)).ToHashSet();
        var now = DateTime.UtcNow;
        var added = 0;
        foreach (var userId in userIds)
        {
            foreach (var kind in LegalDocuments.AllConsents)
            {
                if (present.Add((userId, kind)))
                {
                    db.UserConsents.Add(new UserConsent
                    {
                        Id = Guid.NewGuid(), UserId = userId, Kind = kind, DocumentVersion = LegalDocuments.CurrentVersion, AcceptedAt = now,
                    });
                    added++;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    // ------------------------------------------------------------------ products
    private static async Task<(int Inserted, int Updated, int Unchanged, Dictionary<string, Guid> Ids)> SeedProductsAsync(
        FridgeForkDbContext db, CancellationToken ct)
    {
        var existing = await db.Products
            .Where(p => p.ExternalId != null && p.ExternalId.StartsWith(ExternalPrefix))
            .Include(p => p.Translations)
            .ToDictionaryAsync(p => p.ExternalId!, StringComparer.Ordinal, ct);

        int inserted = 0, updated = 0, unchanged = 0;
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;

        foreach (var seed in E2eSeedData.Products)
        {
            var externalId = ExternalPrefix + seed.Key;
            var wanted = new[]
            {
                (Lang: Language.Bg, Names: seed.Bg, Status: TranslationStatus.Source),
                (Lang: Language.En, Names: seed.En, Status: TranslationStatus.Reviewed),
                (Lang: Language.Fi, Names: seed.Fi, Status: TranslationStatus.Reviewed),
            };

            if (!existing.TryGetValue(externalId, out var product))
            {
                product = new Product
                {
                    Id = SeedIds.Product(seed.Key),
                    ExternalId = externalId,
                    Category = seed.Category,
                    IsPantryStaple = seed.IsStaple,
                    Status = ProductStatus.Active,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                foreach (var w in wanted)
                {
                    product.Translations.Add(new ProductTranslation
                    {
                        ProductId = product.Id, Lang = w.Lang, Name = w.Names.Name, Synonyms = [.. w.Names.Synonyms], Status = w.Status, UpdatedAt = now,
                    });
                }

                db.Products.Add(product);
                inserted++;
            }
            else
            {
                var dirty = false;
                if (product.Category != seed.Category || product.IsPantryStaple != seed.IsStaple || product.Status != ProductStatus.Active)
                {
                    product.Category = seed.Category;
                    product.IsPantryStaple = seed.IsStaple;
                    product.Status = ProductStatus.Active;
                    dirty = true;
                }

                foreach (var w in wanted)
                {
                    var translation = product.Translations.FirstOrDefault(t => t.Lang == w.Lang);
                    if (translation is null)
                    {
                        product.Translations.Add(new ProductTranslation
                        {
                            ProductId = product.Id, Lang = w.Lang, Name = w.Names.Name, Synonyms = [.. w.Names.Synonyms], Status = w.Status, UpdatedAt = now,
                        });
                        dirty = true;
                    }
                    else if (translation.Name != w.Names.Name || !translation.Synonyms.SequenceEqual(w.Names.Synonyms))
                    {
                        translation.Name = w.Names.Name;
                        translation.Synonyms = [.. w.Names.Synonyms];
                        translation.UpdatedAt = now;
                        dirty = true;
                    }
                }

                if (dirty)
                {
                    product.UpdatedAt = now;
                    updated++;
                }
                else
                {
                    unchanged++;
                }
            }

            ids[seed.Key] = product.Id;
        }

        await db.SaveChangesAsync(ct);
        return (inserted, updated, unchanged, ids);
    }

    // ------------------------------------------------------------------ recipes
    private static async Task<(int Inserted, int Updated, int Unchanged)> SeedRecipesAsync(
        FridgeForkDbContext db, Dictionary<string, Guid> productIds, Guid adminId, bool reset, CancellationToken ct)
    {
        var externalIds = E2eSeedData.Recipes.Select(r => ExternalPrefix + r.Slug).ToList();
        var existing = await db.Recipes
            .Where(r => r.Origin == Origin.Catalogue && r.ExternalId != null && externalIds.Contains(r.ExternalId))
            .Include(r => r.Translations)
            .Include(r => r.Ingredients).ThenInclude(i => i.Translations)
            .Include(r => r.Steps).ThenInclude(s => s.Translations)
            .AsSplitQuery()
            .ToDictionaryAsync(r => r.ExternalId!, StringComparer.Ordinal, ct);

        int inserted = 0, updated = 0, unchanged = 0;
        var toInsert = new List<Recipe>();
        foreach (var seed in E2eSeedData.Recipes)
        {
            var externalId = ExternalPrefix + seed.Slug;
            var stamp = Stamp(seed);
            if (existing.TryGetValue(externalId, out var current))
            {
                if (!reset && current.SourceHash == stamp)
                {
                    unchanged++;
                    continue;
                }

                db.Recipes.Remove(current);
                updated++;
            }
            else
            {
                inserted++;
            }

            toInsert.Add(Build(seed, stamp, productIds, adminId));
        }

        // Deletes first (same ids and slugs come back), then inserts. Kitchen rows point at recipes with NO ACTION
        // foreign keys, so the ones that reference a recipe about to go are removed first.
        var doomed = db.ChangeTracker.Entries<Recipe>().Where(e => e.State == EntityState.Deleted).Select(e => e.Entity.Id).ToList();
        if (doomed.Count > 0)
        {
            var savedMenus = db.SavedMenus.Where(m => doomed.Contains(m.StarterId) || doomed.Contains(m.MainId) || doomed.Contains(m.DessertId));
            await db.CookbookEntries.Where(e => e.SavedMenuId != null && savedMenus.Any(m => m.UserId == e.UserId && m.MenuId == e.SavedMenuId)).ExecuteDeleteAsync(ct);
            await db.MealPlanEntries.Where(e => e.SavedMenuId != null && savedMenus.Any(m => m.UserId == e.UserId && m.MenuId == e.SavedMenuId)).ExecuteDeleteAsync(ct);
            await savedMenus.ExecuteDeleteAsync(ct);
            await db.KitchenMenuItems.Where(i => doomed.Contains(i.RecipeId)).ExecuteDeleteAsync(ct);
            await db.CookbookEntries.Where(e => e.RecipeId != null && doomed.Contains(e.RecipeId.Value)).ExecuteDeleteAsync(ct);
            await db.MealPlanEntries.Where(e => e.RecipeId != null && doomed.Contains(e.RecipeId.Value)).ExecuteDeleteAsync(ct);
        }

        await db.SaveChangesAsync(ct);
        db.Recipes.AddRange(toInsert);
        await db.SaveChangesAsync(ct);
        return (inserted, updated, unchanged);
    }

    private static Recipe Build(SeedRecipe seed, string stamp, Dictionary<string, Guid> productIds, Guid adminId)
    {
        var now = DateTime.UtcNow;
        var recipe = new Recipe
        {
            Id = SeedIds.Recipe(seed.Slug),
            Slug = seed.Slug,
            ExternalId = ExternalPrefix + seed.Slug,
            SourceHash = stamp,
            Minutes = seed.Minutes,
            BaseServings = seed.Servings,
            Difficulty = seed.Difficulty,
            Course = seed.Course,
            Cuisine = seed.Cuisine,
            ClassificationStatus = ClassificationStatus.Confirmed,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            SourceCategory = "e2e",
            CreatedAt = now,
            UpdatedAt = now,
        };

        var (enStatus, fiStatus) = seed.Review switch
        {
            SeedReview.Visible => (TranslationStatus.Reviewed, TranslationStatus.Reviewed),
            SeedReview.Draft => (TranslationStatus.Draft, TranslationStatus.Draft),
            SeedReview.EnOnly => (TranslationStatus.Reviewed, TranslationStatus.Draft),
            _ => (TranslationStatus.Draft, TranslationStatus.Reviewed),
        };

        var texts = new[]
        {
            (Lang: Language.Bg, Text: seed.Bg, Status: TranslationStatus.Source),
            (Lang: Language.En, Text: seed.En, Status: enStatus),
            (Lang: Language.Fi, Text: seed.Fi, Status: fiStatus),
        };

        foreach (var t in texts)
        {
            var reviewed = t.Status == TranslationStatus.Reviewed;
            recipe.Translations.Add(new RecipeTranslation
            {
                RecipeId = recipe.Id,
                Lang = t.Lang,
                Title = t.Text.Title,
                Description = t.Text.Description,
                Status = t.Status,
                ReviewedBy = reviewed ? adminId : null,
                ReviewedAt = reviewed ? SeedTime : null,
                UpdatedAt = now,
            });
        }

        var position = 1;
        foreach (var line in seed.Ingredients.Split('|'))
        {
            recipe.Ingredients.Add(ParseIngredient(recipe.Id, position++, line, productIds));
        }

        var order = 1;
        foreach (var index in new[] { 0, 1 })
        {
            var step = new RecipeStep { RecipeId = recipe.Id, Order = order++ };
            foreach (var t in texts)
            {
                step.Translations.Add(new RecipeStepTranslation { Lang = t.Lang, Text = index == 0 ? t.Text.Step1 : t.Text.Step2 });
            }

            recipe.Steps.Add(step);
        }

        return recipe;
    }

    internal static RecipeIngredient ParseIngredient(Guid recipeId, int position, string line, Dictionary<string, Guid> productIds)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var optional = parts[^1] == "?";
        if (optional)
        {
            parts = parts[..^1];
        }

        if (parts.Length != 3 || !productIds.TryGetValue(parts[0], out var productId))
        {
            throw new InvalidOperationException($"Bad seed ingredient '{line}'.");
        }

        var unit = parts[2] switch
        {
            "g" => Unit.Gram,
            "ml" => Unit.Millilitre,
            "l" => Unit.Litre,
            "tbsp" => Unit.Tablespoon,
            "tsp" => Unit.Teaspoon,
            "pc" => Unit.Piece,
            "clove" => Unit.Clove,
            "bunch" => Unit.Bunch,
            "sprig" => Unit.Sprig,
            "slice" => Unit.Slice,
            "pinch" => Unit.Pinch,
            "taste" => Unit.ToTaste,
            _ => throw new InvalidOperationException($"Unknown seed unit '{parts[2]}'."),
        };

        var quantity = parts[1] == "-"
            ? new Quantity(null, null, unit)
            : Quantity.Of(decimal.Parse(parts[1], CultureInfo.InvariantCulture), unit);

        return new RecipeIngredient { RecipeId = recipeId, Position = position, ProductId = productId, Quantity = quantity, IsOptional = optional };
    }

    private static string Stamp(SeedRecipe seed)
    {
        var builder = new StringBuilder();
        builder.Append(seed.Slug).Append('|').Append(seed.Course).Append('|').Append(seed.Cuisine).Append('|').Append(seed.Minutes)
            .Append('|').Append(seed.Servings).Append('|').Append(seed.Difficulty).Append('|').Append(seed.Review).Append('|').Append(seed.Ingredients);
        foreach (var t in new[] { seed.Bg, seed.En, seed.Fi })
        {
            builder.Append('|').Append(t.Title).Append('|').Append(t.Description).Append('|').Append(t.Step1).Append('|').Append(t.Step2);
        }

        return StampPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..32].ToLowerInvariant();
    }
}
