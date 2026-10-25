using System.Text.Json.Serialization;
using FridgeFork.Api.Endpoints;
using FridgeFork.Api.Middleware;
using FridgeFork.Infrastructure.Ai;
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
    // RFC 7807 Problem Details for every error, with a traceId and no stack traces.
    builder.Services.AddProblemDetails();

    // ---------------------------------------------------------------- JSON
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        var json = options.SerializerOptions;
        json.Converters.Add(new JsonStringEnumConverter());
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
    // Phase 2: add a database check from AddPersistence(), e.g. .AddDbContextCheck<...>().
    builder.Services.AddHealthChecks();

    // ---------------------------------------------------------------- OpenAPI
    // Built at `dotnet build` into <repo>/openapi/v1.json (see FridgeFork.Api.csproj).
    builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "FridgeFork API",
            Version = "v1",
            Description = "FridgeFork REST API. All routes live under /api/v1.",
        };
        return Task.CompletedTask;
    }));

    // ---------------------------------------------------------------- Modules
    // Each owner exposes one extension from its own folder. Start-up must make NO database
    // (or Gemini) calls: build-time OpenAPI generation runs this file without a database.
    //
    builder.Services.AddPersistence(builder.Configuration);  // domain-data
    builder.Services.AddAi(builder.Configuration);           // ai-integration (Ai:Provider defaults to Fake)

    // application-api: builder.Services.AddApplication();                       // handlers + validators            (Phase 2)
    //                  builder.Services.AddAuth(builder.Configuration);         // FridgeFork.Infrastructure.Auth    (Phase 2)
    //                  builder.Services.AddStorage(builder.Configuration);      // FridgeFork.Infrastructure.Storage (Phase 3)
    //                  builder.Services.AddEmail(builder.Configuration);        // FridgeFork.Infrastructure.Email   (Phase 3)

    var app = builder.Build();

    // ---------------------------------------------------------------- Pipeline
    app.UseExceptionHandler();
    app.UseStatusCodePages();

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseSecurityHeaders();
    app.UseSerilogRequestLogging();
    app.UseCors();

    // Phase 2: app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();

    app.MapHealthChecks("/health");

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
