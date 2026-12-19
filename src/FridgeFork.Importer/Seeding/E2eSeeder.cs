using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Organizations;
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
    string PremiumPassword = "E2e-Premium-Passw0rd!",
    string CompanyAdminEmail = "companyadmin@e2e.fridgefork.test",
    string CompanyAdminPassword = "E2e-CompanyAdmin-Passw0rd!",
    string CompanyUserEmail = "companyuser@e2e.fridgefork.test",
    string CompanyUserPassword = "E2e-CompanyUser-Passw0rd!",
    string OtherCoEmail = "otherco@e2e.fridgefork.test",
    string OtherCoPassword = "E2e-OtherCo-Passw0rd!",
    string SubscriberEmail = "subscriber@e2e.fridgefork.test",
    string SubscriberPassword = "E2e-Subscriber-Passw0rd!",
    string BusinessAdminEmail = "businessadmin@e2e.fridgefork.test",
    string BusinessAdminPassword = "E2e-BusinessAdmin-Passw0rd!",
    string Kitchen1Email = "kitchen1@e2e.fridgefork.test",
    string Kitchen1Password = "E2e-Kitchen1-Passw0rd!",
    string Kitchen2Email = "kitchen2@e2e.fridgefork.test",
    string Kitchen2Password = "E2e-Kitchen2-Passw0rd!",
    string BgUserEmail = "bguser@e2e.fridgefork.test",
    string BgUserPassword = "E2e-BgUser-Passw0rd!")
{
    /// <summary>Every e2e account email (consents, spin ledger).</summary>
    public IReadOnlyList<string> AllEmails => [AdminEmail, UserEmail, User2Email, SuperAdminEmail, ProEmail, PremiumEmail, CompanyAdminEmail, CompanyUserEmail, OtherCoEmail, SubscriberEmail, BusinessAdminEmail, Kitchen1Email, Kitchen2Email, BgUserEmail];
}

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
        var e2eUserIds = options.AllEmails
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
            var companyUserId = SeedIds.User(options.CompanyUserEmail);
            var cleared = await db.ShoppingListItems
                .Where(i => i.UserId == adminId || i.UserId == userId || i.UserId == user2Id || i.UserId == superAdminId || i.UserId == companyUserId)
                .ExecuteDeleteAsync(ct);
            await db.ShoppingListRecipes
                .Where(r => r.UserId == adminId || r.UserId == userId || r.UserId == user2Id || r.UserId == superAdminId || r.UserId == companyUserId)
                .ExecuteDeleteAsync(ct);
            if (cleared > 0)
            {
                log.WriteLine($"shopping lists: {cleared} item(s) cleared");
            }
        }

        var (pIns, pUpd, pSame, productIds) = await SeedProductsAsync(db, ct);
        await E2eNutritionSeeder.SeedAsync(db, productIds, ct);
        var (rIns, rUpd, rSame) = await SeedRecipesAsync(db, productIds, adminId, options.Reset, ct);
        var nutritionCalculated = await E2eNutritionSeeder.SeedRecipeNutritionAsync(db, ct);
        await SeedCompanyFridgesAsync(db, options, productIds, ct);
        await SeedRetailersAsync(db, ct);
        await SeedSubscriptionAsync(db, options, ct);

        var result = new SeedResult(pIns, pUpd, pSame, rIns, rUpd, rSame, usersChanged);
        log.WriteLine($"products: {pIns} inserted, {pUpd} updated, {pSame} unchanged");
        log.WriteLine($"recipes:  {rIns} inserted, {rUpd} updated, {rSame} unchanged");
        log.WriteLine($"users:    {usersChanged} created or updated");
        log.WriteLine($"nutrition: {nutritionCalculated} recipe(s) calculated");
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
        changed += await EnsureUserAsync(users, keyStore, options.ProEmail, options.ProPassword, "E2E Pro", Roles.StoredRolesFor(RoleLevel.Pro), null, ct, countryCode: "FI");
        changed += await EnsureUserAsync(users, keyStore, options.PremiumEmail, options.PremiumPassword, "E2E Premium", Roles.StoredRolesFor(RoleLevel.Premium), null, ct, countryCode: "FI");

        // Organizations and their members. A company admin holds the Premium ladder roles plus CompanyAdmin (outside the
        // ladder), has no 2FA and no expiry. The company user is Pro so the extra fridge stays visible.
        var db = sp.GetRequiredService<FridgeForkDbContext>();
        var companyId = await EnsureOrganizationAsync(db, SeedIds.For("org:e2e-company"), "E2E Company", "E2E-0001", "BG", ct);
        var otherId = await EnsureOrganizationAsync(db, SeedIds.For("org:e2e-other-co"), "E2E Other Co", "E2E-0002", "FI", ct);
        string[] companyAdminRoles = [.. Roles.StoredRolesFor(RoleLevel.Premium), Roles.CompanyAdmin];
        changed += await EnsureUserAsync(users, keyStore, options.CompanyAdminEmail, options.CompanyAdminPassword, "E2E Company Admin", companyAdminRoles, null, ct, companyId, companyUserLimit: 25, countryCode: "FI");
        changed += await EnsureUserAsync(users, keyStore, options.CompanyUserEmail, options.CompanyUserPassword, "E2E Company User", Roles.StoredRolesFor(RoleLevel.Pro), null, ct, companyId, createdBy: SeedIds.User(options.CompanyAdminEmail), countryCode: "FI");
        changed += await EnsureUserAsync(users, keyStore, options.OtherCoEmail, options.OtherCoPassword, "E2E Other Co User", Roles.StoredRolesFor(RoleLevel.User), null, ct, otherId);
        // Pro through a (Fake-provider) yearly subscription; the subscription itself is seeded by SeedSubscriptionAsync.
        changed += await EnsureUserAsync(users, keyStore, options.SubscriberEmail, options.SubscriberPassword, "E2E Subscriber", Roles.StoredRolesFor(RoleLevel.Pro), null, ct);

        // Business organization: 3 paid kitchens, active far into the future. Member kitchens are plain User accounts
        // (the organization's Business plan lifts their limits).
        var businessId = await EnsureOrganizationAsync(db, SeedIds.For("org:e2e-business"), "E2E Business Kitchens", "E2E-0003", "FI", ct,
            OrganizationPlan.Business, 3, new DateTime(2099, 12, 31, 0, 0, 0, DateTimeKind.Utc));
        changed += await EnsureUserAsync(users, keyStore, options.BusinessAdminEmail, options.BusinessAdminPassword, "E2E Business Admin", companyAdminRoles, null, ct, businessId, companyUserLimit: 3, countryCode: "FI");
        changed += await EnsureUserAsync(users, keyStore, options.Kitchen1Email, options.Kitchen1Password, "E2E Kitchen One", Roles.StoredRolesFor(RoleLevel.User), null, ct, businessId, createdBy: SeedIds.User(options.BusinessAdminEmail), countryCode: "FI");
        changed += await EnsureUserAsync(users, keyStore, options.Kitchen2Email, options.Kitchen2Password, "E2E Kitchen Two", Roles.StoredRolesFor(RoleLevel.User), null, ct, businessId, createdBy: SeedIds.User(options.BusinessAdminEmail), countryCode: "FI");

        // Free user registered with country BG: Bulgarian price region.
        changed += await EnsureUserAsync(users, keyStore, options.BgUserEmail, options.BgUserPassword, "E2E BG User", Roles.StoredRolesFor(RoleLevel.User), null, ct, countryCode: "BG", priceRegion: PriceRegion.Bulgaria);
        return changed;
    }

    /// <summary>
    /// The subscriber account's Active Pro yearly subscription: concluded two days ago (inside the 14-day withdrawal
    /// window), immediate start ticked, one initial payment (EUR 53.89 net + 25.5 % VAT), confirmation sent. Created once;
    /// with <c>Reset</c> it is rebuilt (so a withdrawal spec can run again).
    /// </summary>
    private static async Task SeedSubscriptionAsync(FridgeForkDbContext db, SeedOptions options, CancellationToken ct)
    {
        var userId = SeedIds.User(options.SubscriberEmail);
        var subscriptionId = SeedIds.For("subscription:e2e-subscriber");
        var exists = await db.Subscriptions.AnyAsync(s => s.Id == subscriptionId, ct);
        if (exists && !options.Reset)
        {
            return;
        }

        if (exists)
        {
            var paymentIds = db.SubscriptionPayments.Where(p => p.SubscriptionId == subscriptionId).Select(p => p.Id);
            await db.Refunds.Where(r => paymentIds.Contains(r.PaymentId)).ExecuteDeleteAsync(ct);
            await db.WithdrawalRequests.Where(w => w.SubscriptionId == subscriptionId).ExecuteDeleteAsync(ct);
            await db.ImmediateStartConsents.Where(c => c.SubscriptionId == subscriptionId).ExecuteDeleteAsync(ct);
            await db.SubscriptionPayments.Where(p => p.SubscriptionId == subscriptionId).ExecuteDeleteAsync(ct);
            await db.Subscriptions.Where(s => s.Id == subscriptionId).ExecuteDeleteAsync(ct);
        }

        var concluded = DateTime.UtcNow.AddDays(-2);
        var periodEnd = concluded.AddYears(1);
        const decimal net = 53.89m;
        var vat = Math.Round(net * 0.255m, 2, MidpointRounding.AwayFromZero);
        db.Subscriptions.Add(new Subscription
        {
            Id = subscriptionId, UserId = userId, Provider = PaymentProvider.Fake,
            ProviderCustomerId = "fake_cus_e2e_subscriber", ProviderSubscriptionId = "fake_sub_e2e_subscriber",
            ProviderCheckoutId = "fake_cs_e2e_subscriber", RenewalMode = RenewalMode.AutoRenew, PaymentMethodType = PaymentMethodType.Card,
            Tier = BillingTier.Pro, Period = BillingPeriod.Yearly, Status = SubscriptionStatus.Active,
            ContractConcludedAt = concluded, ServiceStartedAt = concluded, CurrentPeriodStart = concluded, CurrentPeriodEnd = periodEnd,
            WithdrawalDeadline = concluded.AddDays(14),
        });
        await db.SaveChangesAsync(ct);

        db.SubscriptionPayments.Add(new SubscriptionPayment
        {
            Id = SeedIds.For("subscription-payment:e2e-subscriber:initial"), SubscriptionId = subscriptionId,
            ProviderInvoiceId = "fake_in_e2e_subscriber", ProviderPaymentRef = "fake_pi_e2e_subscriber",
            PeriodStart = concluded, PeriodEnd = periodEnd, PaidAt = concluded,
            AmountNet = net, Vat = vat, AmountGross = net + vat, Currency = "EUR", RefundedAmount = 0m, IsInitial = true,
        });
        db.ImmediateStartConsents.Add(new ImmediateStartConsent
        {
            Id = SeedIds.For("subscription-consent:e2e-subscriber"), UserId = userId, CheckoutId = "fake_cs_e2e_subscriber",
            Ticked = true, InitiallyTicked = true, ConsentedAt = concluded, WordingVersion = "e2e-1",
            WordingTextHash = new string('0', 64), Language = Language.En, Tier = BillingTier.Pro, Period = BillingPeriod.Yearly,
            QuotedGross = net + vat, Currency = "EUR", SubscriptionId = subscriptionId, ConfirmationSentAt = concluded,
        });
        await db.SaveChangesAsync(ct);
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.ProExpiresAt, (DateTime?)periodEnd), ct);
    }

    private static async Task<Guid> EnsureOrganizationAsync(FridgeForkDbContext db, Guid id, string name, string registryId, string countryCode, CancellationToken ct,
        OrganizationPlan plan = OrganizationPlan.None, int? businessKitchens = null, DateTime? businessExpiresAt = null)
    {
        var normalized = FridgeFork.Application.Abstractions.Companies.OrganizationRegistryId.Normalize(registryId);
        var existing = await db.Organizations.FirstOrDefaultAsync(o => o.NormalizedRegistryId == normalized, ct);
        if (existing is not null)
        {
            if (existing.Name != name || existing.DeactivatedAt is not null || existing.Plan != plan
                || existing.BusinessKitchens != businessKitchens || existing.BusinessExpiresAt != businessExpiresAt)
            {
                existing.Name = name;
                existing.Plan = plan;
                existing.BusinessKitchens = businessKitchens;
                existing.BusinessExpiresAt = businessExpiresAt;
                existing.DeactivatedAt = null;
                existing.DeactivatedBy = null;
                existing.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }

            return existing.Id;
        }

        var now = DateTime.UtcNow;
        db.Organizations.Add(new FridgeFork.Domain.Organizations.Organization
        {
            Id = id, Name = name, RegistryId = registryId, NormalizedRegistryId = normalized, CountryCode = countryCode, CreatedAt = now, UpdatedAt = now,
            Plan = plan, BusinessKitchens = businessKitchens, BusinessExpiresAt = businessExpiresAt,
        });
        await db.SaveChangesAsync(ct);
        return id;
    }

    private static async Task SeedRetailersAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        await EnsureRetailerAsync(db, "e2e-shop", "E2E Shop", FridgeFork.Domain.Retailers.RetailerKind.Consumer, FridgeFork.Domain.Retailers.RetailerVisibility.Public, "https://shop.e2e.test/", "https://shop.e2e.test/search?q={q}", 10, ct);
        await EnsureRetailerAsync(db, "e2e-wholesale", "E2E Wholesale", FridgeFork.Domain.Retailers.RetailerKind.Wholesale, FridgeFork.Domain.Retailers.RetailerVisibility.Restricted, "https://wholesale.e2e.test/", "https://wholesale.e2e.test/haku?q={q}", 20, ct);
    }

    private static async Task EnsureRetailerAsync(FridgeForkDbContext db, string code, string name, FridgeFork.Domain.Retailers.RetailerKind kind, FridgeFork.Domain.Retailers.RetailerVisibility visibility, string home, string search, int sort, CancellationToken ct)
    {
        var r = await db.Retailers.FirstOrDefaultAsync(x => x.Code == code, ct);
        var now = DateTime.UtcNow;
        if (r is null)
        {
            r = new FridgeFork.Domain.Retailers.Retailer { Id = SeedIds.For("retailer:" + code), Code = code, CreatedAt = now };
            db.Retailers.Add(r);
        }

        r.Name = name; r.CountryCode = "FI"; r.Kind = kind; r.Visibility = visibility; r.IsEnabled = true; r.SortOrder = sort;
        r.HomeUrl = home; r.SearchUrlTemplate = search; r.SearchLanguage = Language.Fi;
        r.Capabilities = FridgeFork.Domain.Retailers.RetailerCapabilities.SearchLink; r.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }

    // The company user's fridges: the main fridge (active) and one extra fridge, each with a few products.
    private static async Task SeedCompanyFridgesAsync(FridgeForkDbContext db, SeedOptions options, Dictionary<string, Guid> productIds, CancellationToken ct)
    {
        var userId = SeedIds.User(options.CompanyUserEmail);
        var now = DateTime.UtcNow;
        await EnsureFridgeAsync(db, userId, SeedIds.For("fridge:e2e-company-user:main"), null, true, true, ["egg", "tomato", "cucumber"], productIds, now, ct);
        await EnsureFridgeAsync(db, userId, SeedIds.For("fridge:e2e-company-user:restaurant-2"), "Restaurant 2", false, false, ["potato", "onion", "sirene"], productIds, now, ct);
    }

    private static async Task EnsureFridgeAsync(
        FridgeForkDbContext db, Guid userId, Guid fridgeId, string? name, bool isMain, bool isActive, string[] productKeys,
        Dictionary<string, Guid> productIds, DateTime now, CancellationToken ct)
    {
        var fridge = await db.Fridges.FirstOrDefaultAsync(f => f.Id == fridgeId, ct);
        if (fridge is null)
        {
            // Another main fridge may exist already (lazily created by a sign-in): leave the seeded main to that one.
            if (isMain && await db.Fridges.AnyAsync(f => f.UserId == userId && f.IsMain, ct))
            {
                fridgeId = await db.Fridges.Where(f => f.UserId == userId && f.IsMain).Select(f => f.Id).FirstAsync(ct);
                fridge = await db.Fridges.FirstAsync(f => f.Id == fridgeId, ct);
            }
            else
            {
                fridge = new Fridge { Id = fridgeId, UserId = userId, Name = name, IsMain = isMain, IsActive = isActive, CreatedAt = now, UpdatedAt = now };
                db.Fridges.Add(fridge);
                await db.SaveChangesAsync(ct);
            }
        }

        fridgeId = fridge.Id;
        var have = await db.UserFridgeItems.Where(i => i.FridgeId == fridgeId).Select(i => i.ProductId).ToListAsync(ct);
        foreach (var key in productKeys)
        {
            var productId = productIds[key];
            if (!have.Contains(productId))
            {
                db.UserFridgeItems.Add(new UserFridgeItem
                {
                    FridgeId = fridgeId, ProductId = productId, Quantity = Quantity.Unspecified,
                    Source = FridgeItemSource.Manual, AddedAt = now, UpdatedAt = now,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task<int> EnsureUserAsync(
        UserManager<ApplicationUser> users, IUserAuthenticatorKeyStore<ApplicationUser> store, string email, string password, string displayName, IReadOnlyList<string> roleNames, string? totpKey, CancellationToken ct, Guid? organizationId = null, Guid? createdBy = null, int? companyUserLimit = null, string? countryCode = null, PriceRegion? priceRegion = null)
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
                OrganizationId = organizationId,
                CreatedBy = createdBy,
                CompanyUserLimit = companyUserLimit,
                CountryCode = countryCode,
                PriceRegion = priceRegion ?? PriceRegion.Europe,
            };
            IdentitySupport.Throw(await users.CreateAsync(user, password), "create user " + email);
            changed = true;
        }
        else
        {
            if (!user.EmailConfirmed || user.DisplayName != displayName || user.OrganizationId != organizationId || user.CreatedBy != createdBy || user.CompanyUserLimit != companyUserLimit || (countryCode is not null && user.CountryCode != countryCode) || (priceRegion is not null && user.PriceRegion != priceRegion) || user.LockoutEnd is not null || user.AccessFailedCount != 0
                || user.FailedLoginWindowStartedAt is not null || user.DeletedAt is not null || user.DeletedBy is not null)
            {
                user.DeletedAt = null;
                user.DeletedBy = null;
                user.EmailConfirmed = true;
                user.DisplayName = displayName;
                user.OrganizationId = organizationId;
                user.CreatedBy = createdBy;
                user.CompanyUserLimit = companyUserLimit;
                if (countryCode is not null)
                {
                    user.CountryCode = countryCode;
                }

                if (priceRegion is not null)
                {
                    user.PriceRegion = priceRegion.Value;
                }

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
        var userIds = options.AllEmails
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
            if (!E2eSeedData.ProductTraits.TryGetValue(seed.Key, out var traits))
            {
                throw new InvalidOperationException($"Seed product '{seed.Key}' has no diet traits in E2eSeedData.ProductTraits.");
            }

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
                product.SuggestDietTraits(traits);
                ApplySeedAllergens(product, seed.Key, now);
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

                // Unclassified or still the seed's own suggestion: keep in step with the seed. An admin-confirmed row is left alone.
                if ((product.DietStatus != ClassificationStatus.Suggested || product.DietTraits != traits) && product.SuggestDietTraits(traits))
                {
                    dirty = true;
                }

                if (ApplySeedAllergens(product, seed.Key, now))
                {
                    dirty = true;
                }

                foreach (var w in wanted)
                {
                    var translation =product.Translations.FirstOrDefault(t => t.Lang == w.Lang);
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

    /// <summary>Brings a seeded product's allergens in step with <see cref="E2eSeedData.ProductAllergens"/>; returns whether anything changed.</summary>
    private static bool ApplySeedAllergens(Product product, string key, DateTime now)
    {
        if (!E2eSeedData.ProductAllergens.TryGetValue(key, out var wanted))
        {
            return false;
        }

        var normalized = AllergenRules.Normalize(wanted.Allergens);
        if (wanted.Confirmed)
        {
            if (product.AllergenStatus == ClassificationStatus.Confirmed && product.Allergens == normalized)
            {
                return false;
            }

            product.ConfirmAllergens(wanted.Allergens, null, now);
            return true;
        }

        if (product.AllergenStatus == ClassificationStatus.Suggested && product.Allergens == normalized
            && product.AllergenDraftConfidence == wanted.Confidence && product.AllergenDraftReason == wanted.Reason)
        {
            return false;
        }

        return product.SuggestAllergens(wanted.Allergens, wanted.Confidence, wanted.Reason);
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
            ContentSource = seed.Source,
            SourceUrl = seed.SourceUrl,
            Visibility = Visibility.Public,
            SourceCategory = "e2e",
            CreatedAt = now,
            UpdatedAt = now,
        };
        recipe.SuggestMediterranean(E2eSeedData.IsMediterranean(seed.Cuisine));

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
            .Append('|').Append(seed.Servings).Append('|').Append(seed.Difficulty).Append('|').Append(seed.Review).Append('|').Append(seed.Ingredients)
            .Append('|').Append(seed.Source).Append('|').Append(seed.SourceUrl).Append('|').Append(E2eSeedData.IsMediterranean(seed.Cuisine));
        foreach (var t in new[] { seed.Bg, seed.En, seed.Fi })
        {
            builder.Append('|').Append(t.Title).Append('|').Append(t.Description).Append('|').Append(t.Step1).Append('|').Append(t.Step2);
        }

        return StampPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..32].ToLowerInvariant();
    }
}
