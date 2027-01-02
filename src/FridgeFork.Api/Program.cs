using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Api.Ai;
using FridgeFork.Api.Auth;
using FridgeFork.Api.Catalogue;
using FridgeFork.Api.Endpoints;
using FridgeFork.Api.Hosting;
using FridgeFork.Api.Http;
using FridgeFork.Api.Nutrition;
using FridgeFork.Api.Middleware;
using FridgeFork.Api.RecipeImages;
using FridgeFork.Application;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Contact;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Application.ShoppingList;
using FridgeFork.Application.Site;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Application.Abstractions.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Email;
using FridgeFork.Infrastructure.Payments;
using FridgeFork.Infrastructure.Sms;
using FridgeFork.Infrastructure.Storage;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using Serilog;

// Bootstrap logger: captures start-up failures before configuration is read.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // ---------------------------------------------------------------- Logging
    // Console only. Request logging records method, path, status and timing: no query strings,
    // bodies, headers, IPs or user identifiers (no PII).
    // preserveStaticLogger: the host builds its own logger instead of reloading and freezing the shared static
    // bootstrap logger, so several hosts in one process (WebApplicationFactory tests) can start in parallel.
    builder.Services.AddSerilog((services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(), preserveStaticLogger: true);

    // ---------------------------------------------------------------- Kestrel
    // 1 MB request body limit. Photo upload endpoints raise it to 5 MB per endpoint
    // (IHttpMaxRequestBodySizeFeature / RequestSizeLimit metadata).
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.AddServerHeader = false;
        kestrel.Limits.MaxRequestBodySize = 1 * 1024 * 1024;
    });

    // ---------------------------------------------------------------- Errors
    // RFC 7807 Problem Details for every error, with a traceId, a stable `type` URI, a localized title and no
    // stack traces. Application exceptions map to fixed codes in ApiExceptionHandler.
    builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = Problems.Customize);
    builder.Services.AddExceptionHandler<ApiExceptionHandler>();

    // ---------------------------------------------------------------- Localization
    // Problem Details titles from Localization/ProblemMessages{,.bg,.fi}.resx, in the culture RequestLanguageMiddleware sets.
    builder.Services.AddLocalization();

    // ---------------------------------------------------------------- JSON
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        var json = options.SerializerOptions;
        // Enums are camelCase strings on the wire: "bg", "dairyAndEggs", "toTaste", "recipesAndMenus".
        json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        json.NumberHandling = JsonNumberHandling.Strict;
        json.PropertyNameCaseInsensitive = false;
        json.AllowDuplicateProperties = false;
    });

    // ---------------------------------------------------------------- CORS
    // The web origin only (Development: the Vite dev server), with credentials for the refresh cookie.
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowCredentials()
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
        .AllowAnyHeader()
        .WithExposedHeaders("ETag", "Location", "Retry-After", "Content-Language")));

    // ---------------------------------------------------------------- HSTS (outside Development)
    builder.Services.AddHsts(hsts =>
    {
        hsts.MaxAge = TimeSpan.FromDays(365);
        hsts.IncludeSubDomains = true;
    });

    // ---------------------------------------------------------------- Health
    // /health: liveness (200 while Healthy or Degraded). /health/ready: 503 until the catalogue index has loaded.
    builder.Services.AddHealthChecks()
        .AddCheck<CatalogueIndexHealthCheck>(CatalogueIndexHealthCheck.Name, tags: [CatalogueIndexHealthCheck.ReadyTag]);

    // ---------------------------------------------------------------- OpenAPI
    // Built at `dotnet build` into <repo>/openapi/v1.json (see FridgeFork.Api.csproj).
    // OpenAPI 3.1 (the generator's default): Orval 8 reads 3.1, including `type: [..., "null"]` and `oneOf` with null.
    builder.Services.AddOpenApi("v1", options =>
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "FridgeFork API",
                Version = "v1",
                Description =
                    "FridgeFork REST API. All routes live under /api/v1. The response language comes from `?lang=bg|en|fi`, " +
                    "then `Accept-Language`, then `bg`, and is echoed in `Content-Language`. Errors are RFC 7807 Problem " +
                    "Details with a stable `type` URI under `{App:PublicWebBaseUrl}/problems/` (default https://fridgefork.app/problems/; " +
                    "branch on its last segment) and a `traceId`. Every response carries `X-Robots-Tag: noindex`.",
            };
            return Task.CompletedTask;
        });
        options.AddSchemaTransformer(OpenApiTransformers.StringEnums);
        options.AddDocumentTransformer(OpenApiTransformers.BearerSecurityScheme);
        options.AddDocumentTransformer(OpenApiTransformers.DietCodeEnum);
        options.AddOperationTransformer(OpenApiTransformers.BearerRequirement);
        options.AddOperationTransformer(OpenApiTransformers.EnumParameters);
        // Last: `\n` line endings in every description, so the contract is the same on Windows and Linux builds.
        options.AddDocumentTransformer(OpenApiTransformers.NormalizeNewlines);
    });

    // ---------------------------------------------------------------- Modules
    // Each owner exposes one extension from its own folder. Start-up must make NO database
    // (or Gemini) calls: build-time OpenAPI generation runs this file without a database.
    //
    builder.Services.AddPersistence(builder.Configuration);  // domain-data
    builder.Services.AddAi(builder.Configuration);           // ai-integration (Ai:Provider defaults to Fake)

    // AI Management: the API is the host that seeds the managed AI configuration (first read on an empty database, from the
    // effective Ai:OpenRouter options; usage rows are then recorded with source Api). The router is lazy: nothing is read at
    // start-up. The importer never seeds. SuperAdmin → AI Management shows the provider and whether its key is set.
    builder.Services.Configure<AiRoutingOptions>(routing => routing.SeedIfEmpty = true);
    builder.Services.AddSingleton<IAiProviderStatus, AiProviderStatus>();

    // Limits:{Free,Pro,Premium,Business}:{RecipeSpins,MenuSpins,SavedRecipes,SavedMenus,CustomMenus,Cookbooks,
    // PlannerDaysAhead,ExtraFridges} (defaults Free 1/1/1/1/0/0/0/0, Pro 9/9/49/49/19/19/14/1, Premium ∞/∞/99/99/99/99/366/3,
    // Business all ∞ with PlannerDaysAhead 366; null = unlimited), read lazily so test hosts can override it. Registered
    // before AddApplication(), whose default registration then stays out. Feeds the capabilities, the spin, save, My
    // Kitchen and fridge handlers (through PlanAccessResolver: a member of an organization with an active Business plan
    // gets the Business limits and Premium features) and GET /plans.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(PlanLimitsOptions.SectionName).Get<PlanLimitsOptions>()
        ?? new PlanLimitsOptions());

    // ShoppingList:MaxItems (default 200), read lazily so test hosts can override it (integration tests use 3).
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(ShoppingListOptions.SectionName).Get<ShoppingListOptions>()
        ?? new ShoppingListOptions());

    // Fridge:MaxItems (default 100, equal to the matching engine's fridge limit), read lazily so test hosts can override it.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(FridgeOptions.SectionName).Get<FridgeOptions>()
        ?? new FridgeOptions());

    // SnapFridge:* (SnapMyFridge: Enabled, MinLevel, ProDailyLimit 9, PoorPhotoAllowance 3, MonthlyCap 20,000, MaxImageEdge 1,280,
    // HistoryRetentionDays 90), read lazily so test hosts can override it. Also feeds the capabilities on GET /me and
    // snapFridgeAvailable on GET /plans. The defaults (Enabled, MinLevel Pro) keep dev and E2E working. The beta (plan §17,
    // row 4) sets SnapFridge__MinLevel=Admin in the deployed environment: Pro/Premium then get canSnapFridge=false,
    // snapFridgeInBeta=true and 403 feature-in-beta; /plans answers snapFridgeAvailable=false. Opening it = MinLevel=Pro.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(SnapFridgeOptions.SectionName).Get<SnapFridgeOptions>()
        ?? new SnapFridgeOptions());

    // ShoppingBasket:Enabled (false in appsettings.json, true in Testing) / ShoppingBasket:AllowedHostSuffixes (default
    // empty = any https host; entries may hold several suffixes separated by ';'), read lazily so test hosts can override
    // them. Enabled is only the fallback of the Admin feature switch (/admin/features/smart-basket): once an Admin saves
    // the global switch it no longer applies, and a company override wins over both (IFeatureAvailability, read per
    // request, never at start-up). Feeds canUseSmartBasket / smartBasketEnabled on GET /me, the /me/shopping-basket
    // handlers and the admin retailer URL validation. No database or network access here.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(ShoppingBasketOptions.SectionName).Get<ShoppingBasketOptions>()
        ?? new ShoppingBasketOptions());

    // Nutrition:* (Enabled false = the fallback of the "nutrition" feature switch, so public nutrition ships off;
    // RecalcEnabled true (Testing false), RecalcBatchSize 500, RecalcMaxBackoffMinutes 60), read lazily so test hosts can
    // override it. Feeds IFeatureAvailability, NutritionAccess, NutritionRecalcWorker and POST /ops/jobs/nutrition-recalc. No
    // database access here.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(NutritionOptions.SectionName).Get<NutritionOptions>()
        ?? new NutritionOptions());

    // UserRecipes:DailyLimit (default 5 submissions in any 24 hours; appsettings.Testing.json raises it for the E2E story),
    // read lazily so test hosts can override it.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(UserRecipesOptions.SectionName).Get<UserRecipesOptions>()
        ?? new UserRecipesOptions());

    // Comments:MaxPerWindow / Comments:WindowMinutes (default 10 comments in any 10 minutes), read lazily so test hosts can
    // override them.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(CommentsOptions.SectionName).Get<CommentsOptions>()
        ?? new CommentsOptions());

    // Plans:* (Currency EUR, TrialDays 7, DefaultRegion Europe, RegionByCountry {BG: Bulgaria}, RegionByLanguage
    // {bg: Bulgaria}, Regions:{Europe,Bulgaria}:{Pro,Premium,Business}:{Monthly,Yearly} gross prices incl. VAT): GET /plans,
    // the price region set at registration and the fake gateway's quotes. Read lazily so test hosts can override them.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(PlansOptions.SectionName).Get<PlansOptions>() ?? new PlansOptions());

    // Billing:* (Provider Fake | Stripe, default Fake; CheckoutEnabled false; Stripe:{SecretKey, WebhookSecret} from
    // user-secrets / env only, Stripe:LookupKeys:{Europe,Bulgaria}:* (tax-inclusive prices), AutomaticTax, BankTransferCountry NL; Withdrawal:{PeriodDays 14,
    // TimeZone Europe/Helsinki, ProportionateCompensationEnabled false, StartNowDefaultTicked true,
    // ApprovedConsentWordingVersions}; RenewalReminders:Enabled false), read lazily so test hosts can override it. Also
    // feeds checkoutEnabled on GET /plans. Nothing here talks to Stripe: the gateway builds its client on first use.
    builder.Services.AddSingleton(provider =>
        provider.GetRequiredService<IConfiguration>().GetSection(BillingOptions.SectionName).Get<BillingOptions>()
        ?? new BillingOptions());

    // TwoFactor:Sms:Enabled (default false): the hidden SMS 2FA. While off, the SMS endpoints answer 404. Read lazily so
    // test hosts can override it.
    builder.Services.AddSingleton(provider => new TwoFactorSmsOptions
    {
        Enabled = provider.GetRequiredService<IConfiguration>().GetValue<bool?>("TwoFactor:Sms:Enabled") ?? false,
    });

    // App:PublicWebBaseUrl: the web app's address, for links in e-mails (password reset). When set it must be an
    // absolute http(s) URL; it is required whenever e-mail is actually sent (Email:Mode other than None).
    // App:PublicApiBaseUrl: the API's own address, for the e-mail links that open an API address (Business checkout, prepaid
    // pay links); the web address when unset. Checked at start-up; read lazily, so test hosts can override them.
    builder.Services.AddOptions<AppOptions>()
        .Bind(builder.Configuration.GetSection(AppOptions.SectionName))
        .Validate(app => AppOptions.IsValidBaseUrl(app.PublicWebBaseUrl),
            "App:PublicWebBaseUrl must be an absolute http(s) URL without query, fragment or user info.")
        .Validate(app => AppOptions.IsValidBaseUrl(app.PublicApiBaseUrl),
            "App:PublicApiBaseUrl must be an absolute http(s) URL without query, fragment or user info.")
        .Validate<IOptions<EmailOptions>>(
            (app, email) => email.Value.Mode == EmailMode.None || !string.IsNullOrWhiteSpace(app.PublicWebBaseUrl),
            "App:PublicWebBaseUrl is required when Email:Mode sends e-mail.")
        .ValidateOnStart();
    builder.Services.AddSingleton(provider => provider.GetRequiredService<IOptions<AppOptions>>().Value);

    // Contact:GeneralInbox / Contact:PartnersInbox (default info@ / partners@fridgefork.com): where contact-form messages
    // go. Each must be one plain e-mail address; checked at start-up, read lazily so test hosts can override them.
    builder.Services.AddOptions<ContactOptions>()
        .Bind(builder.Configuration.GetSection(ContactOptions.SectionName))
        .Validate(contact => ContactOptions.IsValidAddress(contact.GeneralInbox) && ContactOptions.IsValidAddress(contact.PartnersInbox),
            "Contact:GeneralInbox and Contact:PartnersInbox must each be one plain e-mail address.")
        .ValidateOnStart();
    builder.Services.AddSingleton(provider => provider.GetRequiredService<IOptions<ContactOptions>>().Value);
    builder.Services.AddApplication();                     // application-api: handlers, validators, catalogue index, local engine

    // Validation messages name fields as the JSON does ("'productId' must not be empty"), in the request's language.
    FluentValidation.ValidatorOptions.Global.DisplayNameResolver = (_, member, _) =>
        member is null ? null : JsonNames.CamelCasePath(member.Name);
    // ---------------------------------------------------------------- Auth
    // Identity + 15-minute JWTs + rotating refresh cookie + admin TOTP (Infrastructure/Auth), the policies every
    // protected endpoint names, rate limits on /auth/*, and the Origin check of the refresh endpoint.
    builder.Services.AddAuth(builder.Configuration, builder.Environment);  // application-api: FridgeFork.Infrastructure.Auth
    builder.Services.AddFridgeForkAuthorization();
    builder.Services.AddFridgeForkRateLimits();  // our own limiter, disposed with the host (see Http/RateLimits.cs)
    builder.Services.AddSingleton<OriginCheck>();
    // The legal re-acceptance gate caches "this account is up to date" per user (LegalAcceptanceMiddleware).
    builder.Services.AddMemoryCache();

    // ---------------------------------------------------------------- E-mail
    // Email:Mode = None (default: log a warning, send nothing) | Pickup (Development: .eml files under .local/mail) |
    // Smtp (production: Purelymail as info@fridgefork.com; Email:Smtp:UserName / Password from user-secrets or
    // Email__Smtp__* environment variables, never the repo).
    builder.Services.AddEmail(builder.Configuration, builder.Environment);  // application-api: FridgeFork.Infrastructure.Email

    // ---------------------------------------------------------------- SMS
    // Sms:Mode = None (default: log a warning, send nothing) | File (Development: .txt files under .local/sms). No real
    // provider yet; used only by the hidden SMS 2FA (TwoFactor:Sms:Enabled).
    builder.Services.AddSms(builder.Configuration, builder.Environment);  // application-api: FridgeFork.Infrastructure.Sms

    // ---------------------------------------------------------------- Storage
    // Storage:Provider = FileSystem (default: .local/storage) | R2 (Storage:R2:*). Avatars today, recipe photos later.
    builder.Services.AddStorage(builder.Configuration, builder.Environment);  // application-api: FridgeFork.Infrastructure.Storage

    // ---------------------------------------------------------------- Payments
    // Billing:Provider = Fake (default: in memory; Testing drives it through POST /billing/fake/checkout/{id}/complete) |
    // Stripe (Billing:Stripe:SecretKey / WebhookSecret from user-secrets or Billing__Stripe__* environment variables).
    // Registered after AddPersistence(), whose IBillingStore (domain-data) wins over the 503 placeholder.
    builder.Services.AddPayments();  // application-api: FridgeFork.Infrastructure.Payments
    // The billing job is an endpoint (POST /ops/jobs/billing, called hourly with the ops key), not a worker, so the database
    // can sleep. Billing:Jobs:Enabled (default true; Testing false): deferred prepaid starts, ended prepaid years, unsent
    // confirmations; Billing:RenewalReminders:Enabled (default false): prepaid renewal reminders.

    // ---------------------------------------------------------------- Recipe photos
    // RecipeImages:Enabled (default false; true in Development only): a background worker finds a CC0 FoodiesFeed photo for
    // every recipe without one and stores it through the image store. Registers options, the "foodiesfeed" HTTP client, the
    // sitemap source, the downloader, the photo cache and the handler. The worker itself is registered in Development only
    // (it polls the database), and returns at once when it is disabled.
    // RecipeImages:Search (on in Development) adds stock-photo search sources (Pixabay, registered only when
    // RecipeImages:Search:Pixabay:ApiKey is set in user-secrets / an environment variable).
    builder.Services.AddRecipeImages(builder.Configuration);  // application-api: FridgeFork.Infrastructure.Storage
    if (builder.Environment.IsDevelopment())
    {
        builder.Services.AddHostedService<RecipeImageBackfillWorker>();
    }

    // ---------------------------------------------------------------- Launch switch
    // Launch:Public (default false; the Testing environment defaults to true). Read lazily, so test hosts can override it.
    builder.Services.AddSingleton(provider => new LaunchSettings(
        provider.GetRequiredService<IConfiguration>().GetValue<bool?>("Launch:Public")
        ?? provider.GetRequiredService<IHostEnvironment>().IsEnvironment("Testing")));

    // ---------------------------------------------------------------- Background work
    // No hosted service may poll the database: a serverless database pauses only when nothing queries it, and the API may
    // scale to zero. Periodic work is a job endpoint (/ops/jobs/*, Endpoints/OpsEndpoints.cs) that an external scheduler calls
    // with the ops key: billing hourly; scan-history retention, AI call-log retention and the nutrition safety net daily.

    // The in-memory caches (catalogue index, rating totals, comment counts) are loaded once after start-up, never during it.
    // Later changes update them in-process: production runs exactly one replica.
    builder.Services.AddHostedService<StartupWarmup>();

    // Recalculates stale, outdated and missing recipe nutrition when a change signals it (NutritionRecalcSignal) and once
    // when the catalogue index is loaded; between signals it waits in memory (Nutrition:Recalc*; off in Testing).
    builder.Services.AddHostedService<NutritionRecalcWorker>();

    // ---------------------------------------------------------------- DI validation
    // Development validates the container (scopes and every registration) on build, so a missing port fails start-up.
    builder.Host.UseDefaultServiceProvider((context, options) =>
    {
        options.ValidateScopes = context.HostingEnvironment.IsDevelopment();
        options.ValidateOnBuild = context.HostingEnvironment.IsDevelopment();
    });

    var app = builder.Build();

    // ---------------------------------------------------------------- Deployment settings
    // Outside Development and Testing: stops here, naming every setting that is missing or only right locally (fake
    // providers, no e-mail, ...). See Hosting/DeploymentSettingsCheck.cs and docs/deploy/settings.md.
    app.CheckDeploymentSettings();

    // ---------------------------------------------------------------- Pipeline
    // The client's IP and scheme first, before anything reads them (request logging, HSTS, authentication, rate limits).
    // ForwardedHeaders:{Enabled false, ForwardLimit 2, KnownNetworks:{Ingress, Cloudflare}}: off by default (nothing is
    // added to the pipeline); on behind Cloudflare and the Container Apps ingress. Enabled without a trusted network, or
    // with an invalid one, stops start-up. See Http/TrustedProxies.cs.
    app.UseTrustedProxies();
    // Request logging outermost, outside the exception handler: it sees the final status code, so problems that
    // ApiExceptionHandler maps (400, 401, 403, 404, 409, 412, 428, 503) log at their real status, at Information
    // below 500, and only true unhandled exceptions (500) log as errors. The exception itself is logged once, by the
    // exception handler middleware, and only when no IExceptionHandler handled it.
    // The host's own logger, explicitly: with preserveStaticLogger the middleware would otherwise fall back to the static
    // bootstrap logger, which ignores the Serilog:* configuration and is shared by every host in the process.
    app.UseSerilogRequestLogging(options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>());
    // Language next: it sets the UI culture, so every Problem Details below is localized.
    app.UseRequestLanguage();
    app.UseExceptionHandler();
    app.UseStatusCodePages();

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseSecurityHeaders();
    app.UseCors();

    app.UseAuthentication();
    app.UseAuthorization();
    app.UseFridgeForkRateLimits();
    // Changed Terms / Privacy not yet accepted: /me and /admin writes answer 403 legal-acceptance-required (reads and
    // POST /me/legal-acceptance stay open).
    app.UseLegalAcceptanceGate();

    app.MapHealthChecks("/health");
    app.MapHealthChecks("/health/ready", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains(CatalogueIndexHealthCheck.ReadyTag),
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
        },
    });

    if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
    {
        app.MapOpenApi();
    }

    if (app.Environment.IsDevelopment())
    {
        app.MapScalarApiReference(scalar => scalar.WithTitle("FridgeFork API"));
    }

    app.MapApiV1();

    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    // HostAbortedException is expected during build-time OpenAPI generation, so it is rethrown.
    // The bootstrap logger is console-only and synchronous, so nothing needs flushing. It is deliberately not
    // closed or disposed: other hosts in the same process (tests) may still be using the static logger.
    Log.Fatal(ex, "FridgeFork.Api terminated unexpectedly");
    return 1;
}
