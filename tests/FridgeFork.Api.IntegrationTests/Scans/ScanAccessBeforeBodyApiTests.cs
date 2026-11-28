using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The access check runs before the body is read (<c>POST /me/fridge/scans</c>, the endpoint reads the form by hand after
/// <c>ScanFridgePhotoHandler.EnsureAccess()</c>). A caller who may not scan gets the access answer whatever the body is:
/// a non-multipart body (<c>application/json</c>, <c>text/plain</c>, no Content-Type) is 401 for a guest, 403 for a User or
/// a Pro with the feature switched off, and 415 only for a Pro. A multipart body over 6 MB is 401 or 403 for a guest or a
/// User, never 413. None of these reaches the AI or uses quota.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanAccessBeforeBodyApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    /// <summary>The non-multipart bodies: JSON, plain text, and a body with no Content-Type at all.</summary>
    public static TheoryData<string> NonMultipartBodies => new("json", "text", "none");

    [Theory]
    [MemberData(nameof(NonMultipartBodies))]
    public async Task AGuest_Gets401_WhateverTheNonMultipartBody(string body)
    {
        await StartScansAsync();
        var calls = AiCalls;

        using var response = await PostNonMultipartAsync(bearer: null, body);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"body {body}");
        AiCalls.ShouldBe(calls);
    }

    [Theory]
    [MemberData(nameof(NonMultipartBodies))]
    public async Task AUser_Gets403FeatureRequiresPro_WhateverTheNonMultipartBody(string body)
    {
        await StartScansAsync();
        var user = await SignInAtAsync(RoleLevel.User);
        var calls = AiCalls;

        using var response = await PostNonMultipartAsync(user.Token, body);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-requires-pro", $"body {body}");
        AiCalls.ShouldBe(calls);
        (await ScanRowsAsync(user.UserId)).ShouldBe(0);
    }

    [Theory]
    [MemberData(nameof(NonMultipartBodies))]
    public async Task AProWithTheFeatureSwitchedOff_Gets403FeatureDisabled_WhateverTheNonMultipartBody(string body)
    {
        await StartScansAsync(Settings(("SnapFridge:Enabled", "false")));
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var calls = AiCalls;

        using var response = await PostNonMultipartAsync(pro.Token, body);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-disabled", $"body {body}");
        AiCalls.ShouldBe(calls);
        (await ScanRowsAsync(pro.UserId)).ShouldBe(0, "no scan row, so no quota was reserved");
    }

    [Theory]
    [MemberData(nameof(NonMultipartBodies))]
    public async Task APro_Gets415UnsupportedMediaType_WhateverTheNonMultipartBody(string body)
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var calls = AiCalls;

        using var response = await PostNonMultipartAsync(pro.Token, body);

        await response.ShouldBeProblemAsync(HttpStatusCode.UnsupportedMediaType, "unsupported-media-type");
        AiCalls.ShouldBe(calls, $"body {body}: no AI call");
        (await ScanRowsAsync(pro.UserId)).ShouldBe(0);
        Used(await QuotaOkAsync(pro.Token)).ShouldBe(0, $"body {body}: no quota used");
    }

    [Fact]
    public async Task AGuest_Gets401_NotPayloadTooLarge_ForAMultipartBodyOver6Mb()
    {
        await StartScansAsync();
        var calls = AiCalls;

        using var response = await ScanAsync(bearer: null, OverSixMegabytes());

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        AiCalls.ShouldBe(calls);
    }

    [Fact]
    public async Task AUser_Gets403FeatureRequiresPro_NotPayloadTooLarge_ForAMultipartBodyOver6Mb()
    {
        await StartScansAsync();
        var user = await SignInAtAsync(RoleLevel.User);
        var calls = AiCalls;

        using var response = await ScanAsync(user.Token, OverSixMegabytes());

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-requires-pro");
        AiCalls.ShouldBe(calls);
        (await ScanRowsAsync(user.UserId)).ShouldBe(0);
    }

    /// <summary>A multipart body a little over the 6 MB request limit (the file itself is over 5 MB too).</summary>
    private static byte[] OverSixMegabytes() => new byte[6 * 1024 * 1024 + 64 * 1024];

    /// <summary>POSTs a body that is not multipart: <c>json</c> (<c>{}</c>), <c>text</c> (plain text), or <c>none</c> (bytes, no Content-Type).</summary>
    private async Task<HttpResponseMessage> PostNonMultipartAsync(string? bearer, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ScansUrl}?lang=en");
        request.Content = body switch
        {
            "json" => new StringContent("{}", Encoding.UTF8, "application/json"),
            "text" => new StringContent("just some text, not a photo", Encoding.UTF8, "text/plain"),
            "none" => WithoutContentType(Encoding.UTF8.GetBytes("a photo with no content type")),
            _ => throw new ArgumentOutOfRangeException(nameof(body), body, "Unknown body kind."),
        };

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await App.Client.SendAsync(request, Token);
    }

    private static ByteArrayContent WithoutContentType(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = null;
        return content;
    }
}
