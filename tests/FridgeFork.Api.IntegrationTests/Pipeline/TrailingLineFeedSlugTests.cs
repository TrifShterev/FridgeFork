using System.Net;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// Regression: <c>GET /api/v1/recipes/{slug}</c> rejects a slug with a trailing line feed (validation, 400), and a plain slug
/// is not a validation error. No database: the in-memory guest catalogue.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class TrailingLineFeedSlugTests(GuestTestingApiFactory factory) : IClassFixture<GuestTestingApiFactory>
{
    [Fact]
    public async Task ASlugWithATrailingLineFeed_IsRejectedAsValidation()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/recipes/apple-pie%0A", TestContext.Current.CancellationToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
    }

    [Fact]
    public async Task APlainSlug_IsNotAValidationError_Control()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/recipes/apple-pie", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldNotBe(HttpStatusCode.BadRequest);
    }
}
