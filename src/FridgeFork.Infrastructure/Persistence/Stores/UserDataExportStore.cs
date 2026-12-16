using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Reads everything a user owns for the GDPR export (see <see cref="IUserDataExportStore"/>). Read-only, no tracking, no
/// transaction, on a private context. Only the account's own columns are selected (never a hash, stamp, key or token), and
/// every query is filtered by the user. Lists are sorted in memory so the order does not depend on how the database
/// collates enum names or GUIDs.
/// </summary>
public sealed class UserDataExportStore(DbContextOptions<FridgeForkDbContext> options) : IUserDataExportStore
{
    public async Task<UserDataExport?> GetAsync(Guid userId, Language language, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

        var profile = await ReadProfileAsync(db, userId, cancellationToken);
        if (profile is null)
        {
            return null;
        }

        // ---- the user's own rows ----
        var fridges = await db.Fridges.Where(f => f.UserId == userId).ToListAsync(cancellationToken);
        var fridgeIds = fridges.Select(f => f.Id).ToList();
        var fridgeItems = await db.UserFridgeItems.Where(i => fridgeIds.Contains(i.FridgeId)).ToListAsync(cancellationToken);
        var savedRecipes = await db.SavedRecipes.Where(s => s.UserId == userId).ToListAsync(cancellationToken);
        var ratings = await db.RecipeRatings.Where(r => r.UserId == userId).ToListAsync(cancellationToken);
        var savedMenus = await db.SavedMenus.Where(m => m.UserId == userId).ToListAsync(cancellationToken);
        var kitchenMenus = await db.KitchenMenus.Include(m => m.Items).Where(m => m.UserId == userId).AsSplitQuery().ToListAsync(cancellationToken);
        var cookbooks = await db.Cookbooks.Include(c => c.Entries).Where(c => c.UserId == userId).AsSplitQuery().ToListAsync(cancellationToken);
        var plan = await db.MealPlanEntries.Where(e => e.UserId == userId).ToListAsync(cancellationToken);
        var listItems = await db.ShoppingListItems.Include(i => i.Sources).Where(i => i.UserId == userId).AsSplitQuery().ToListAsync(cancellationToken);
        var listRecipes = await db.ShoppingListRecipes.Where(r => r.UserId == userId).ToListAsync(cancellationToken);
        var comments = await db.Comments.Where(c => c.AuthorId == userId).ToListAsync(cancellationToken);
        var scans = await db.FridgeScans
            .Where(s => s.UserId == userId)
            .Select(s => new
            {
                s.Id,
                s.CreatedAt,
                s.Status,
                s.ImageQuality,
                s.ConfirmedAt,
                Detections = s.Detections.Count(),
                Added = s.Detections.Count(d => d.Outcome == FridgeFork.Domain.Fridge.DetectionOutcome.Accepted
                    || d.Outcome == FridgeFork.Domain.Fridge.DetectionOutcome.Edited),
            })
            .ToListAsync(cancellationToken);
        var consents = await db.UserConsents.Where(c => c.UserId == userId).ToListAsync(cancellationToken);
        var own = await db.Recipes
            .Where(r => r.AuthorId == userId && r.DeletedAt == null && r.Origin == Origin.User)
            .Include(r => r.Translations)
            .Include(r => r.Steps).ThenInclude(s => s.Translations)
            .Include(r => r.Ingredients).ThenInclude(i => i.Translations)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        // ---- billing ----
        var subs = await db.Subscriptions.Where(s => s.UserId == userId).ToListAsync(cancellationToken);
        var subIds = subs.Select(s => s.Id).ToList();
        var pays = await db.SubscriptionPayments.Where(p => subIds.Contains(p.SubscriptionId)).ToListAsync(cancellationToken);
        var payIds = pays.Select(p => p.Id).ToList();
        var refunds = await db.Refunds.Where(r => payIds.Contains(r.PaymentId)).ToListAsync(cancellationToken);
        var basketPrefs = await db.UserShoppingPreferences
            .Where(p => p.UserId == userId)
            .Join(db.Retailers, p => p.RetailerId, r => r.Id, (p, r) => new { p.CountryCode, r.Code, r.Name, p.UpdatedAt })
            .ToListAsync(cancellationToken);
        var basketGrants = await db.RetailerAccessGrants
            .Where(g => g.UserId == userId)
            .Join(db.Retailers, g => g.RetailerId, r => r.Id, (g, r) => new { r.Code, r.Name, g.GrantedAt, g.Id, g.Note })
            .ToListAsync(cancellationToken);
        var startConsents = await db.ImmediateStartConsents.Where(c => c.UserId == userId).ToListAsync(cancellationToken);
        var withdrawals = await db.WithdrawalRequests.Where(w => w.UserId == userId).ToListAsync(cancellationToken);
        var billing = new ExportBilling(
            [.. subs.OrderBy(s => s.ContractConcludedAt).ThenBy(s => s.Id).Select(s => new ExportSubscription(
                s.Id, s.Provider, s.ProviderCustomerId, s.ProviderSubscriptionId, s.ProviderCheckoutId, s.RenewalMode,
                s.PaymentMethodType, s.Tier, s.Period, s.Status, s.ContractConcludedAt, s.ServiceStartsAt, s.ServiceStartedAt,
                s.CurrentPeriodStart, s.CurrentPeriodEnd, s.CanceledAt, s.WithdrawalDeadline)
            {
                Region = s.Region,
                Quantity = s.Quantity,
                TrialEndsAt = s.TrialEndsAt,
                OrganizationId = s.OrganizationId,
            })],
            [.. pays.OrderBy(p => p.PaidAt).ThenBy(p => p.Id).Select(p => new ExportSubscriptionPayment(
                p.Id, p.SubscriptionId, p.ProviderInvoiceId, p.ProviderPaymentRef, p.PeriodStart, p.PeriodEnd, p.PaidAt,
                p.AmountNet, p.Vat, p.AmountGross, p.Currency, p.RefundedAmount, p.IsInitial))],
            [.. refunds.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => new ExportRefund(
                r.Id, r.PaymentId, r.Kind, r.Amount, r.Reason, r.InitiatedBy != null, r.ProviderRefundId, r.Status, r.CreatedAt, r.CompletedAt))],
            [.. startConsents.OrderBy(c => c.ConsentedAt).ThenBy(c => c.Id).Select(c => new ExportImmediateStartConsent(
                c.Id, c.SubscriptionId, c.CheckoutId, c.Ticked, c.InitiallyTicked, c.ConsentedAt, c.WordingVersion,
                c.WordingTextHash, c.Language, c.Tier, c.Period, c.QuotedGross, c.Currency, c.Ip, c.UserAgent, c.ConfirmationSentAt))],
            [.. withdrawals.OrderBy(w => w.ReceivedAt).ThenBy(w => w.Id).Select(w => new ExportWithdrawal(
                w.Id, w.SubscriptionId, w.Channel, w.ReceivedAt, w.Name, w.Email, w.ContractRef, w.Status,
                w.CompensationAmount, w.RefundAmount, w.CalculationJson, w.AckSentAt, w.RefundDueBy))]);

        // ---- readable names ----
        var recipeIds = new HashSet<Guid>();
        recipeIds.UnionWith(savedRecipes.Select(s => s.RecipeId));
        recipeIds.UnionWith(ratings.Select(r => r.RecipeId));
        foreach (var m in savedMenus)
        {
            recipeIds.UnionWith([m.StarterId, m.MainId, m.DessertId]);
        }

        recipeIds.UnionWith(kitchenMenus.SelectMany(m => m.Items).Select(i => i.RecipeId));
        recipeIds.UnionWith(cookbooks.SelectMany(c => c.Entries).Where(e => e.RecipeId != null).Select(e => e.RecipeId!.Value));
        recipeIds.UnionWith(plan.Where(e => e.RecipeId != null).Select(e => e.RecipeId!.Value));
        recipeIds.UnionWith(listItems.SelectMany(i => i.Sources).Select(s => s.RecipeId));
        recipeIds.UnionWith(listRecipes.Select(r => r.RecipeId));
        recipeIds.UnionWith(comments.Select(c => c.RecipeId));

        var productIds = new HashSet<Guid>();
        productIds.UnionWith(fridgeItems.Select(i => i.ProductId));
        productIds.UnionWith(listItems.Select(i => i.ProductId));
        productIds.UnionWith(own.SelectMany(r => r.Ingredients).Select(i => i.ProductId));

        var recipeTitles = await RecipeTitlesAsync(db, recipeIds, language, cancellationToken);
        var productNames = await ProductNamesAsync(db, productIds, language, cancellationToken);
        var savedMenuNames = savedMenus.ToDictionary(m => m.MenuId, m => m.Name ?? m.Theme);
        var kitchenMenuNames = kitchenMenus.ToDictionary(m => m.Id, m => (string?)m.Name);

        ExportRecipeRef Ref(Guid id) => new(id, recipeTitles.GetValueOrDefault(id));
        string? ProductName(Guid id) => productNames.GetValueOrDefault(id);
        static ExportQuantity Q(Quantity q) => new(q.Amount, q.AmountMax, q.Unit);

        ExportKitchenItem Kitchen(int position, KitchenItemKind kind, Guid? recipeId, Guid? savedMenuId, Guid? kitchenMenuId)
        {
            return kind switch
            {
                KitchenItemKind.Recipe when recipeId is { } r => new ExportKitchenItem(position, kind, r, recipeTitles.GetValueOrDefault(r)),
                KitchenItemKind.SavedMenu when savedMenuId is { } s => new ExportKitchenItem(position, kind, s, savedMenuNames.GetValueOrDefault(s)),
                KitchenItemKind.KitchenMenu when kitchenMenuId is { } k => new ExportKitchenItem(position, kind, k, kitchenMenuNames.GetValueOrDefault(k)),
                _ => new ExportKitchenItem(position, kind, Guid.Empty, null),
            };
        }

        // ---- fridges: the resolved active fridge is the visible flagged one, else the main one ----
        var activeId = (fridges.FirstOrDefault(f => f.IsActive && f.HiddenAt == null) ?? fridges.FirstOrDefault(f => f.IsMain))?.Id;
        var exportFridges = fridges
            .OrderByDescending(f => f.IsMain).ThenBy(f => f.CreatedAt).ThenBy(f => f.Id)
            .Select(f => new ExportFridge(
                f.Id,
                f.Name,
                f.IsMain,
                f.Id == activeId,
                f.HiddenAt != null,
                f.CreatedAt,
                [.. fridgeItems.Where(i => i.FridgeId == f.Id)
                    .OrderBy(i => i.AddedAt).ThenBy(i => i.ProductId)
                    .Select(i => new ExportFridgeItem(i.ProductId, ProductName(i.ProductId), Q(i.Quantity), i.ExpiresOn, i.Source, i.AddedAt, i.UpdatedAt))]))
            .ToList();

        return new UserDataExport(
            profile,
            exportFridges,
            [.. savedRecipes.OrderByDescending(s => s.SavedAt).ThenBy(s => s.RecipeId)
                .Select(s => new ExportSavedRecipe(s.RecipeId, recipeTitles.GetValueOrDefault(s.RecipeId), s.SavedAt, s.HiddenAt != null))],
            [.. savedMenus.OrderByDescending(m => m.SavedAt).ThenBy(m => m.MenuId)
                .Select(m => new ExportSavedMenu(m.MenuId, m.Name, m.Theme, Ref(m.StarterId), Ref(m.MainId), Ref(m.DessertId), m.SavedAt, m.HiddenAt != null))],
            [.. kitchenMenus.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
                .Select(m => new ExportCustomMenu(
                    m.Id,
                    m.Name,
                    m.CreatedAt,
                    m.UpdatedAt,
                    m.HiddenAt != null,
                    [.. m.Items.OrderBy(i => i.Position).Select(i => new ExportCustomMenuItem(i.Position, i.Course, Ref(i.RecipeId)))]))],
            [.. cookbooks.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
                .Select(c => new ExportCookbook(
                    c.Id,
                    c.Name,
                    c.Description,
                    c.CreatedAt,
                    c.UpdatedAt,
                    c.HiddenAt != null,
                    [.. c.Entries.OrderBy(e => e.Position).Select(e => Kitchen(e.Position, e.Kind, e.RecipeId, e.SavedMenuId, e.KitchenMenuId))]))],
            [.. plan.OrderBy(e => e.Date).ThenBy(e => (int)e.Slot).ThenBy(e => e.Position)
                .Select(e => new ExportMealPlanEntry(e.Date, e.Slot, Kitchen(e.Position, e.Kind, e.RecipeId, e.SavedMenuId, e.KitchenMenuId), e.Servings, e.CreatedAt, e.Time))],
            new ExportShoppingList(
                [.. listItems.OrderBy(i => i.AddedAt).ThenBy(i => i.ProductId)
                    .Select(i => new ExportShoppingListItem(
                        i.ProductId,
                        ProductName(i.ProductId),
                        i.IsManual,
                        i.IsChecked,
                        i.FridgeQuantity is { } fq ? Q(fq) : null,
                        i.AddedAt,
                        i.UpdatedAt,
                        [.. i.Sources.OrderBy(s => s.RecipeId).ThenBy(s => s.Position)
                            .Select(s => new ExportShoppingListSource(Ref(s.RecipeId), Q(s.Quantity)))]))],
                [.. listRecipes.OrderBy(r => r.RecipeId).Select(r => new ExportShoppingListRecipe(Ref(r.RecipeId), r.Servings, r.UpdatedAt))]),
            [.. own.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => ToExport(r, ProductName, Q))],
            [.. comments.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
                .Select(c => new ExportComment(c.Id, Ref(c.RecipeId), c.ThreadId, c.ReplyToId, c.Body, c.CreatedAt, c.EditedAt, c.EditedByAdmin, c.HiddenAt, c.DeletedAt))],
            [.. scans.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
                .Select(s => new ExportScan(s.Id, s.CreatedAt, s.Status, s.ImageQuality, s.ConfirmedAt, s.Detections, s.Added))],
            [.. consents.OrderBy(c => c.AcceptedAt).ThenBy(c => (int)c.Kind)
                .Select(c => new ExportLegalAcceptance(c.Kind, c.DocumentVersion, c.AcceptedAt))])
        {
            Billing = billing,
            ShoppingBasket = new ExportShoppingBasket(
                [.. basketPrefs.OrderBy(p => p.CountryCode, StringComparer.Ordinal)
                    .Select(p => new ExportShoppingPreference(p.CountryCode, p.Code, p.Name, p.UpdatedAt))],
                [.. basketGrants.OrderBy(g => g.GrantedAt).ThenBy(g => g.Id)
                    .Select(g => new ExportRetailerGrant(g.Code, g.Name, g.GrantedAt, g.Note))]),
            Ratings =[.. ratings.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.RecipeId)
                .Select(r => new ExportRating(r.RecipeId, recipeTitles.GetValueOrDefault(r.RecipeId), r.Stars, r.CreatedAt, r.UpdatedAt))],
        };
    }

    private static ExportUserRecipe ToExport(Recipe r, Func<Guid, string?> productName, Func<Quantity, ExportQuantity> q) =>
        new(
            r.Id,
            r.Slug,
            r.Visibility,
            r.RequestedVisibility,
            r.ModerationNote,
            r.Minutes,
            r.PrepMinutes,
            r.CookMinutes,
            r.Difficulty,
            r.BaseServings,
            r.Course,
            r.Cuisine,
            r.ImageKey != null,
            r.CreatedAt,
            r.UpdatedAt,
            [.. r.Translations.OrderBy(t => (int)t.Lang).Select(t => new ExportRecipeText(t.Lang, t.Title, t.Description, t.Status))],
            [.. r.Ingredients.OrderBy(i => i.Position).Select(i => new ExportRecipeIngredient(
                i.Position,
                i.ProductId,
                productName(i.ProductId),
                q(i.Quantity),
                i.IsOptional,
                [.. i.Translations.OrderBy(t => (int)t.Lang).Select(t => new ExportLocalizedText(t.Lang, t.Note))]))],
            [.. r.Steps.OrderBy(s => s.Order).Select(s => new ExportRecipeStep(
                s.Order,
                [.. s.Translations.OrderBy(t => (int)t.Lang).Select(t => new ExportLocalizedText(t.Lang, t.Text))]))]);

    // The account and profile. Only named, non-secret columns are selected.
    private static async Task<ExportProfile?> ReadProfileAsync(FridgeForkDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var u = await db.Users
            .Where(x => x.Id == userId && x.DeletedAt == null)
            .Select(x => new
            {
                x.Id,
                x.Email,
                x.EmailConfirmed,
                x.DisplayName,
                x.PhoneNumber,
                x.AddressLine,
                x.City,
                x.PostCode,
                x.CountryCode,
                x.PreferredLanguage,
                x.ProExpiresAt,
                x.RequestedPlan,
                x.PlanRequestedAt,
                x.CommentEmails,
                x.TwoFactorEnabled,
                x.TwoFactorMethod,
                x.AvatarKind,
                x.AvatarPresetId,
                HasUploadedAvatar = x.AvatarImageKey != null,
                x.CreatedAt,
                x.OrganizationId,
                x.PriceRegion,
                x.TrialUsedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (u is null)
        {
            return null;
        }

        var roleNames = await (
                from ur in db.UserRoles
                join role in db.Roles on ur.RoleId equals role.Id
                where ur.UserId == userId
                select role.Name!)
            .ToListAsync(cancellationToken);
        var providers = await db.UserLogins
            .Where(l => l.UserId == userId)
            .Select(l => l.LoginProvider)
            .Distinct()
            .ToListAsync(cancellationToken);
        providers.Sort(StringComparer.Ordinal);

        var organizationName = u.OrganizationId is null
            ? null
            : await db.Organizations
                .Where(o => o.Id == u.OrganizationId)
                .Select(o => o.Name)
                .FirstOrDefaultAsync(cancellationToken);

        return new ExportProfile(
            u.Id,
            u.Email ?? string.Empty,
            u.EmailConfirmed,
            u.DisplayName,
            u.PhoneNumber,
            u.AddressLine,
            u.City,
            u.PostCode,
            u.CountryCode,
            u.PreferredLanguage,
            Roles.LevelOf(roleNames),
            u.ProExpiresAt,
            u.RequestedPlan,
            u.PlanRequestedAt,
            u.CommentEmails,
            u.TwoFactorEnabled,
            u.TwoFactorMethod,
            u.AvatarKind,
            u.AvatarPresetId,
            u.HasUploadedAvatar,
            providers,
            u.CreatedAt)
        {
            OrganizationName = organizationName,
            IsCompanyAdmin = Roles.IsCompanyAdmin(roleNames),
            PriceRegion = u.PriceRegion,
            TrialUsedAt = u.TrialUsedAt,
        };
    }

    // A recipe's title in the language when that translation may be shown, else the Bulgarian source; gone or
    // soft-deleted recipes have no entry.
    private static async Task<Dictionary<Guid, string>> RecipeTitlesAsync(
        FridgeForkDbContext db,
        HashSet<Guid> ids,
        Language language,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        if (ids.Count == 0)
        {
            return result;
        }

        var list = ids.ToList();
        var rows = await db.RecipeTranslations
            .Where(t => list.Contains(t.RecipeId) && (t.Lang == language || t.Lang == Language.Bg))
            .Where(t => db.Recipes.Any(r => r.Id == t.RecipeId && r.DeletedAt == null))
            .Select(t => new { t.RecipeId, t.Lang, t.Title, t.Status, Origin = db.Recipes.Where(r => r.Id == t.RecipeId).Select(r => r.Origin).First() })
            .ToListAsync(cancellationToken);

        foreach (var group in rows.GroupBy(r => r.RecipeId))
        {
            var shown = group.FirstOrDefault(t => t.Lang == language && IsShown(t.Status, t.Origin));
            var title = (shown ?? group.FirstOrDefault(t => t.Lang == Language.Bg))?.Title;
            if (title is not null)
            {
                result[group.Key] = title;
            }
        }

        return result;
    }

    private static bool IsShown(TranslationStatus status, Origin origin) =>
        status is TranslationStatus.Source or TranslationStatus.Reviewed
        || (status == TranslationStatus.Machine && origin is Origin.User);

    private static async Task<Dictionary<Guid, string>> ProductNamesAsync(
        FridgeForkDbContext db,
        HashSet<Guid> ids,
        Language language,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        if (ids.Count == 0)
        {
            return result;
        }

        var list = ids.ToList();
        var rows = await db.ProductTranslations
            .Where(t => list.Contains(t.ProductId) && (t.Lang == language || t.Lang == Language.Bg))
            .Select(t => new { t.ProductId, t.Lang, t.Name, t.Status })
            .ToListAsync(cancellationToken);
        foreach (var group in rows.GroupBy(r => r.ProductId))
        {
            var shown = group.FirstOrDefault(t => t.Lang == language && t.Status is TranslationStatus.Source or TranslationStatus.Reviewed);
            var name = (shown ?? group.FirstOrDefault(t => t.Lang == Language.Bg))?.Name;
            if (name is not null)
            {
                result[group.Key] = name;
            }
        }

        return result;
    }
}
