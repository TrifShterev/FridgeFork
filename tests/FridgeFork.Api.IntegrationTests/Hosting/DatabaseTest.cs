using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// Base of the database-backed tests: every test starts its own API over a freshly reset database
/// (<see cref="StartAsync"/>) and stops it afterwards. Concrete classes carry
/// a <c>[Collection(DatabaseCollection.X)]</c> + <c>[Trait("DbGroup", "X")]</c> pair (X = A, B, C, D or Serial) and <c>[Trait("Category", "Database")]</c> themselves.
/// </summary>
public abstract class DatabaseTest(SqlServerFixture database) : IAsyncLifetime
{
    protected SqlServerFixture Database { get; } = database;

    protected TestApp App { get; private set; } = null!;

    protected async Task StartAsync(
        Func<FridgeForkDbContext, Task>? seed = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? configureServices = null) =>
        App = await TestApp.StartAsync(Database, seed, settings, configureServices);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        if (App is not null)
        {
            await App.DisposeAsync();
        }
    }
}

public static class ProblemAssertions
{
    public const string TypeBase = "https://fridgefork.app/problems/";

    /// <summary>The slug after <c>/problems/</c> of a problem <c>type</c> URI; the base differs when <c>App:PublicWebBaseUrl</c> is set.</summary>
    public static string SlugOf(string type)
    {
        const string marker = "/problems/";
        var at = type.IndexOf(marker, StringComparison.Ordinal);
        at.ShouldBeGreaterThanOrEqualTo(0, type);
        return type[(at + marker.Length)..];
    }

    /// <summary>
    /// Asserts an RFC 7807 answer of the given status and stable <c>type</c> (<c>https://fridgefork.app/problems/{slug}</c>),
    /// with a title, the status echoed, a traceId and no exception text; returns the body.
    /// </summary>
    public static async Task<JsonElement> ShouldBeProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string slug)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(status, text);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json", text);

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement.Clone();
        SlugOf(root.GetProperty("type").GetString()!).ShouldBe(slug, text);
        root.GetProperty("status").GetInt32().ShouldBe((int)status);
        root.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
        root.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();

        var names = root.EnumerateObject().Select(p => p.Name).ToList();
        names.ShouldNotContain("exception");
        names.ShouldNotContain("stackTrace");
        text.ShouldNotContain("   at ", Case.Sensitive);
        return root;
    }

    /// <summary>The 400 <c>validation</c> answer; returns the names of the fields in <c>errors</c>.</summary>
    public static async Task<string[]> ShouldBeValidationProblemAsync(this HttpResponseMessage response)
    {
        var root = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        return [.. root.GetProperty("errors").EnumerateObject().Select(p => p.Name)];
    }
}
