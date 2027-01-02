namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The versioned REST surface. Every feature maps its endpoints onto this group.
/// </summary>
internal static class ApiV1Endpoints
{
    public const string Prefix = "/api/v1";

    public static RouteGroupBuilder MapApiV1(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup(Prefix);

        // Phase 2 (guest)
        v1.MapSiteStatus();
        v1.MapGuestCatalogue();

        // Phase 2 (auth core + admin review)
        v1.MapAuth();
        v1.MapAdminReview();

        // Roles & Pro: saved recipes and menus, the dashboard (catalogue search and user management live in the
        // guest and admin maps).
        v1.MapMe();

        // Self-service accounts: sign-up (e-mail or Google / Facebook / Apple), e-mail confirmation, profile, avatar, Pro request,
        // self-service 2FA, the Pro prices and the public media route.
        v1.MapAccounts();
        v1.MapConnectedLogins();

        // User-submitted recipes: the author side (/me/recipes) and the admin queue (/admin/submissions).
        v1.MapUserRecipes();
        v1.MapUserSubmissions();

        // Recipe comments: the public list and posting, the author's own edits (/me/comments) and Admin → Comments.
        v1.MapComments();
        v1.MapAdminComments();

        // SnapMyFridge admin statistics (/admin/fridge-scans/stats); the scan endpoints live under /me/fridge/scans.
        v1.MapAdminFridgeScans();

        // Admin → Audit log (/admin/audit): the read-only audit viewer.
        v1.MapAdminAudit();

        // CompanyAdmin: Admin → Organizations (SuperAdmin) and the Company area (/company/*, company admins), plus
        // /me/company-recipes for every member.
        v1.MapAdminOrganizations();
        v1.MapCompany();

        // Smart Shopping Basket: Admin → Retailers (grants) and the shop-hint review; the shopper side lives under
        // /me/shopping-basket (MapMe).
        v1.MapAdminRetailers();

        // Allergen labelling (Phase 1): Admin → Allergens, the review queue and confirmations of product allergens.
        v1.MapAdminAllergens();

        // Nutrition (N2): Admin → Nutrition, the product-to-food review (/admin/nutrition). Visible while the public
        // nutrition switch is off: the review happens before launch.
        v1.MapAdminNutrition();
        // Admin → Feature switches (/admin/features/{key}): the global switch and per-company overrides (smart-basket).
        v1.MapAdminFeatures();

        // SuperAdmin → AI Management: settings and kill switch, feature routes, the model registry and catalogue, model
        // tests and usage (/admin/ai).
        v1.MapAdminAi();

        // The contact form: e-mails the team (never behind the launch switch).
        v1.MapContact();

        // Subscription billing: checkout, my subscription, the payment webhook (and the Testing-only fake driver).
        v1.MapBilling(app.ServiceProvider.GetRequiredService<IHostEnvironment>());

        // Scheduled jobs for the external scheduler (/ops/jobs/*): the ops key only, never behind the launch switch.
        v1.MapOps();

        // Phase 3: v1.MapModeration();
        // Phase 4: v1.MapWebSuggestions();
        // Every endpoint needs a stable .WithName(): Orval names its hooks from it.
        return v1;
    }
}
