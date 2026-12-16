using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Ai;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Ai;

/// <summary>
/// SuperAdmin → AI Management, part 2: feature routes (stale writes, compatibility, the test requirement, audit), the model registry
/// (add, update, remove, refresh), model tests through the Fake provider and the catalogue. Zero real AI calls.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AdminAiFeaturesAndModelsApiTests(SqlServerFixture database) : AdminAiTestBase(database)
{
    private static string[] IssueCodes(JsonElement problem) =>
        [.. problem.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()!)];

    private async Task<(string Token, JsonElement Feature)> StartWithFeatureAsync(string key, IReadOnlyDictionary<string, string?>? settings = null)
    {
        await StartAiAsync(settings);
        var token = await SuperAdminAsync();
        return (token, await FeatureAsync(token, key));
    }

    // ---------------------------------------------------------------- feature PUT

    [Fact]
    public async Task AStaleRowVersion_Is409AiConfigChanged()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-products");
        var stale = FeatureBody(feature);
        await OkAsync(HttpMethod.Put, $"{FeaturesUrl}/classify-products", token, FeatureBody(feature, b => b["temperature"] = 0.4));

        using var response = await PutFeatureAsync(token, "classify-products", stale);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("ai-config-changed");
    }

    [Fact]
    public async Task AnUnknownModelId_Is422AiModelUnknown()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-products");

        using var response = await PutFeatureAsync(token, "classify-products", FeatureBody(feature, b => b["primaryModelId"] = Guid.NewGuid()));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation");
        problem.GetProperty("code").GetString().ShouldBe("ai-model-unknown");
    }

    [Fact]
    public async Task ABatchSlugOnASyncFeature_Is422AiModelIncompatible_WithTheIssues()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-products");
        var batch = await ModelIdAsync(token, LunaBatch);

        using var response = await PutFeatureAsync(token, "classify-products", FeatureBody(feature, b => b["primaryModelId"] = batch));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation");
        problem.GetProperty("code").GetString().ShouldBe("ai-model-incompatible");
        IssueCodes(problem).ShouldContain("sync-batch-slug");
    }

    [Fact]
    public async Task ANonImageModelForFridgeVision_Is422AiModelIncompatible()
    {
        var (token, feature) = await StartWithFeatureAsync("detect-fridge-products");
        var mistral = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();

        using var response = await PutFeatureAsync(token, "detect-fridge-products", FeatureBody(feature, b => b["primaryModelId"] = mistral));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation");
        problem.GetProperty("code").GetString().ShouldBe("ai-model-incompatible");
        IssueCodes(problem).ShouldContain("image-input-required");
    }

    [Fact]
    public async Task TheRemovedWebSearchFeature_IsNotInTheList_AndCannotBeEdited()
    {
        var (token, _) = await StartWithFeatureAsync("classify-products");

        using var list = await SendAsync(HttpMethod.Get, FeaturesUrl, token);
        using var edit = await SendAsync(HttpMethod.Put, $"{FeaturesUrl}/web-recipe-search", token, new { enabled = true });

        (await TestApp.JsonAsync(list)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ShouldNotContain("web-recipe-search");
        edit.StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }


    [Fact]
    public async Task ANewModelWithoutAPassingTest_Is422AiModelNotTested_AndAPassingTestAllowsTheAssignment()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-products");
        var mistral = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();

        using (var untested = await PutFeatureAsync(token, "classify-products", FeatureBody(feature, b => b["primaryModelId"] = mistral)))
        {
            var problem = await untested.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation");
            problem.GetProperty("code").GetString().ShouldBe("ai-model-not-tested");
        }

        (await TestModelAsync(token, mistral, "classify-products")).GetProperty("passed").GetBoolean().ShouldBeTrue();
        var saved = await OkAsync(HttpMethod.Put, $"{FeaturesUrl}/classify-products", token, FeatureBody(feature, b => b["primaryModelId"] = mistral));

        var after = saved.GetProperty("feature");
        after.GetProperty("primary").GetProperty("slug").GetString().ShouldBe(Mistral);
        after.GetProperty("existing").GetBoolean().ShouldBeFalse();
        var audit = (await AuditRowsAsync("ai.feature.update")).ShouldHaveSingleItem();
        audit.DetailsJson.ShouldNotBeNull().ShouldContain(Mistral);
        audit.DetailsJson.Length.ShouldBeLessThanOrEqualTo(4000);
        audit.ActorId.ShouldNotBeNull();
    }

    [Fact]
    public async Task ATestOlderThanSevenDays_NoLongerCounts()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-products");
        var mistral = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();
        await TestModelAsync(token, mistral, "classify-products");
        await WithDbAsync(async db =>
        {
            foreach (var run in await db.AiModelTestRuns.ToListAsync(Token))
            {
                run.CreatedAt = DateTimeOffset.UtcNow.AddDays(-8);
            }

            await db.SaveChangesAsync(Token);
            return 0;
        });

        using var response = await PutFeatureAsync(token, "classify-products", FeatureBody(feature, b => b["primaryModelId"] = mistral));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation");
        problem.GetProperty("code").GetString().ShouldBe("ai-model-not-tested");
    }

    [Fact]
    public async Task AParameterOnlyEdit_OfAnExistingRoute_NeedsNoTest_AndKeepsExisting_AndReturnsWarnings()
    {
        var (token, feature) = await StartWithFeatureAsync("detect-fridge-products");

        var saved = await OkAsync(HttpMethod.Put, $"{FeaturesUrl}/detect-fridge-products", token, FeatureBody(feature, b => b["attemptTimeoutMs"] = 25_000));

        saved.GetProperty("feature").GetProperty("existing").GetBoolean().ShouldBeTrue();
        saved.GetProperty("feature").GetProperty("parameters").GetProperty("attemptTimeoutMs").GetInt32().ShouldBe(25_000);
        saved.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()).ShouldContain("capabilities-unknown");
        (await AuditRowsAsync("ai.feature.update")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task SwappingPrimaryAndFallback_NeedsNoTest()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-products");
        var gemma = feature.GetProperty("primary").GetProperty("id").GetGuid();
        var luna = feature.GetProperty("fallback").GetProperty("id").GetGuid();

        var saved = await OkAsync(
            HttpMethod.Put,
            $"{FeaturesUrl}/classify-products",
            token,
            FeatureBody(feature, b => { b["primaryModelId"] = luna; b["fallbackModelId"] = gemma; }));

        saved.GetProperty("feature").GetProperty("primary").GetProperty("slug").GetString().ShouldBe(Luna);
        saved.GetProperty("feature").GetProperty("fallback").GetProperty("slug").GetString().ShouldBe(Gemma);
    }

    [Fact]
    public async Task ADisabledFeature_IsSavedAndReportedUnavailable()
    {
        var (token, feature) = await StartWithFeatureAsync("classify-recipes");

        var saved = await OkAsync(HttpMethod.Put, $"{FeaturesUrl}/classify-recipes", token, FeatureBody(feature, b => b["enabled"] = false));

        saved.GetProperty("feature").GetProperty("enabled").GetBoolean().ShouldBeFalse();
        saved.GetProperty("feature").GetProperty("available").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task AUserFacingFeature_CannotHaveATimeoutOver240Seconds()
    {
        var (token, feature) = await StartWithFeatureAsync("translate-user-recipe");

        using var response = await PutFeatureAsync(token, "translate-user-recipe", FeatureBody(feature, b => { b["attemptTimeoutMs"] = 30_000; b["totalTimeoutMs"] = 300_000; }));

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldContain(f => f.Equals("totalTimeoutMs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnUnknownFeatureKey_Is404()
    {
        var (token, _) = await StartWithFeatureAsync("classify-products");

        using var response = await SendAsync(HttpMethod.Get, $"{FeaturesUrl}/made-up-feature", token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheNextAiCall_UsesTheNewModel()
    {
        var (token, feature) = await StartWithFeatureAsync("translate-user-recipe");
        var author = await SignInAtAsync(RoleLevel.Pro);
        var mistral = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();
        await TestModelAsync(token, mistral, "translate-user-recipe");
        await OkAsync(HttpMethod.Put, $"{FeaturesUrl}/translate-user-recipe", token, FeatureBody(feature, b => b["primaryModelId"] = mistral));

        using var recipe = await App.PostAsync("/api/v1/me/recipes", UserRecipe("Model swap soup"), author.Token);
        recipe.StatusCode.ShouldBe(HttpStatusCode.Created, await recipe.Content.ReadAsStringAsync(Token));

        var rows = await UsageRowsAsync("translate-user-recipe");
        rows.ShouldContain(r => r.Tier == AiCallTier.Primary && r.RequestedModel == Mistral && r.Outcome == AiCallOutcome.Success);
        rows.ShouldContain(r => r.Tier == AiCallTier.Test && r.RequestedModel == Mistral);
        rows.Where(r => r.Tier != AiCallTier.Test).ShouldAllBe(r => r.RequestedModel == Mistral);
    }

    // ---------------------------------------------------------------- check

    [Fact]
    public async Task TheCheck_ReportsCanSaveLikeThePut_AndWritesNothing()
    {
        var (token, _) = await StartWithFeatureAsync("classify-products");
        var mistral = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();
        var auditBefore = (await AuditRowsAsync("ai.feature.update")).Count;

        var untested = await OkAsync(HttpMethod.Post, $"{FeaturesUrl}/classify-products/check", token, new { enabled = true, primaryModelId = mistral });
        await TestModelAsync(token, mistral, "classify-products");
        var tested = await OkAsync(HttpMethod.Post, $"{FeaturesUrl}/classify-products/check", token, new { enabled = true, primaryModelId = mistral });
        var batch = await OkAsync(HttpMethod.Post, $"{FeaturesUrl}/classify-products/check", token, new { enabled = true, primaryModelId = await ModelIdAsync(token, LunaBatch) });

        untested.GetProperty("compatible").GetBoolean().ShouldBeTrue();
        untested.GetProperty("testRequirementMet").GetBoolean().ShouldBeFalse();
        untested.GetProperty("canSave").GetBoolean().ShouldBeFalse();
        tested.GetProperty("canSave").GetBoolean().ShouldBeTrue();
        tested.GetProperty("primary").GetProperty("satisfied").GetBoolean().ShouldBeTrue();
        batch.GetProperty("compatible").GetBoolean().ShouldBeFalse();
        batch.GetProperty("canSave").GetBoolean().ShouldBeFalse();
        batch.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()).ShouldContain("sync-batch-slug");
        (await AuditRowsAsync("ai.feature.update")).Count.ShouldBe(auditBefore);
    }

    // ---------------------------------------------------------------- models

    [Fact]
    public async Task AddingFromTheFakeCatalogue_Is201_WithDerivedFlags_AndAnAuditRow_AndAddingAgainIs409()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        var model = await AddModelAsync(token, Mistral);

        model.GetProperty("slug").GetString().ShouldBe(Mistral);
        model.GetProperty("source").GetString().ShouldBe("added", StringCompareShould.IgnoreCase);
        model.GetProperty("displayName").GetString().ShouldBe("Mistral: Large 3");
        model.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        model.GetProperty("batchCapable").GetBoolean().ShouldBeTrue();
        model.GetProperty("isBatchSlug").GetBoolean().ShouldBeFalse();
        model.GetProperty("sendsTemperature").GetBoolean().ShouldBeTrue();
        model.GetProperty("disableReasoning").GetBoolean().ShouldBeFalse();
        model.GetProperty("capabilities").GetProperty("contextLength").GetInt32().ShouldBe(131_072);
        model.GetProperty("capabilities").GetProperty("acceptsImages").GetBoolean().ShouldBeFalse();
        model.GetProperty("pricing").GetProperty("promptPerMillionUsd").GetDecimal().ShouldBe(0.50m);
        model.GetProperty("assignedTo").GetArrayLength().ShouldBe(0);
        (await AuditRowsAsync("ai.model.add")).ShouldHaveSingleItem().DetailsJson.ShouldNotBeNull().ShouldContain(Mistral);

        using var again = await SendAsync(HttpMethod.Post, ModelsUrl, token, new { slug = Mistral });
        var problem = await again.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("ai-model-exists");
    }

    [Fact]
    public async Task AddingASlugTheCatalogueDoesNotList_Is422()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Post, ModelsUrl, token, new { slug = "vendor/not-listed-anywhere" });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation");
        problem.GetProperty("code").GetString().ShouldBe("ai-model-not-in-catalogue");
    }

    [Fact]
    public async Task AMalformedSlug_Is400()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Post, ModelsUrl, token, new { slug = "no slash here" });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(f => f.Equals("slug", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DisablingOrRemovingAnAssignedModel_Is409AiModelInUse()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var gemma = await ModelBySlugAsync(token, Gemma);
        var id = gemma.GetProperty("id").GetGuid();
        gemma.GetProperty("assignedTo").GetArrayLength().ShouldBeGreaterThan(0);

        using var disable = await SendAsync(HttpMethod.Patch, $"{ModelsUrl}/{id}", token, new { enabled = false, rowVersion = gemma.GetProperty("rowVersion").GetString() });
        using var delete = await SendAsync(HttpMethod.Delete, $"{ModelsUrl}/{id}", token);

        (await disable.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("ai-model-in-use");
        (await delete.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("ai-model-in-use");
    }

    [Fact]
    public async Task APatchWithAStaleRowVersion_Is409_AndAFreshOneWritesAnAuditRow()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var model = await AddModelAsync(token, Mistral);
        var id = model.GetProperty("id").GetGuid();
        var rowVersion = model.GetProperty("rowVersion").GetString();

        var renamed = await OkAsync(HttpMethod.Patch, $"{ModelsUrl}/{id}", token, new { displayName = "Mistral Renamed", rowVersion });
        using var stale = await SendAsync(HttpMethod.Patch, $"{ModelsUrl}/{id}", token, new { enabled = false, rowVersion });

        renamed.GetProperty("displayName").GetString().ShouldBe("Mistral Renamed");
        (await stale.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("ai-config-changed");
        (await AuditRowsAsync("ai.model.update")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task APatchWithNoFields_Is400()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var model = await AddModelAsync(token, Mistral);

        using var response = await SendAsync(HttpMethod.Patch, $"{ModelsUrl}/{model.GetProperty("id").GetGuid()}", token, new { rowVersion = model.GetProperty("rowVersion").GetString() });

        await response.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task RemovingAnUnassignedModel_Is204_WithItsTestRunsCascaded_AndAnAuditRow()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var id = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();
        await TestModelAsync(token, id, "classify-products");
        (await WithDbAsync(db => db.AiModelTestRuns.CountAsync(r => r.ModelId == id, Token))).ShouldBe(1);

        await OkAsync(HttpMethod.Delete, $"{ModelsUrl}/{id}", token, expected: HttpStatusCode.NoContent);

        (await WithDbAsync(db => db.AiModelTestRuns.CountAsync(r => r.ModelId == id, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.AiModels.CountAsync(m => m.Id == id, Token))).ShouldBe(0);
        (await AuditRowsAsync("ai.model.remove")).ShouldHaveSingleItem();
        using var gone = await SendAsync(HttpMethod.Delete, $"{ModelsUrl}/{id}", token);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Refresh_UpdatesTheCapabilitySnapshot_ButNotTheSwitchTheNameOrTheFlags()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var seeded = await ModelBySlugAsync(token, Luna);
        var id = seeded.GetProperty("id").GetGuid();
        seeded.GetProperty("capabilities").GetProperty("known").GetBoolean().ShouldBeFalse();
        var renamed = await OkAsync(
            HttpMethod.Patch,
            $"{ModelsUrl}/{id}",
            token,
            new { displayName = "My Luna", sendsTemperature = true, rowVersion = seeded.GetProperty("rowVersion").GetString() });

        var refreshed = await OkAsync(HttpMethod.Post, $"{ModelsUrl}/{id}/refresh", token);

        refreshed.GetProperty("displayName").GetString().ShouldBe("My Luna");
        refreshed.GetProperty("sendsTemperature").GetBoolean().ShouldBeTrue();
        refreshed.GetProperty("enabled").GetBoolean().ShouldBe(renamed.GetProperty("enabled").GetBoolean());
        refreshed.GetProperty("disableReasoning").GetBoolean().ShouldBe(renamed.GetProperty("disableReasoning").GetBoolean());
        refreshed.GetProperty("capabilities").GetProperty("known").GetBoolean().ShouldBeTrue();
        refreshed.GetProperty("capabilities").GetProperty("contextLength").GetInt32().ShouldBe(400_000);
        refreshed.GetProperty("refreshedAt").ValueKind.ShouldNotBe(JsonValueKind.Null);
        refreshed.GetProperty("pricing").GetProperty("promptPerMillionUsd").GetDecimal().ShouldBe(1.25m);
    }

    [Fact]
    public async Task ARefreshOfAModelTheCatalogueNoLongerLists_Is422()
    {
        await StartAiAsync(Settings(("Ai:OpenRouter:InstantModel", "vendor/not-in-the-catalogue")));
        var token = await SuperAdminAsync();
        var id = await ModelIdAsync(token, "vendor/not-in-the-catalogue");

        using var response = await SendAsync(HttpMethod.Post, $"{ModelsUrl}/{id}/refresh", token);

        (await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "validation")).GetProperty("code").GetString().ShouldBe("ai-model-not-in-catalogue");
    }

    // ---------------------------------------------------------------- tests endpoint

    [Fact]
    public async Task ATestRun_GoesThroughTheFake_IsStored_AuditedAndRecordedAsTestUsage()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var id = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();
        var callsBefore = AiCalls;

        var first = await TestModelAsync(token, id, "classify-products");
        var second = await TestModelAsync(token, id, "translate-recipes");

        first.GetProperty("passed").GetBoolean().ShouldBeTrue();
        first.GetProperty("featureKey").GetString().ShouldBe("classify-products");
        first.GetProperty("countsForAssignment").GetBoolean().ShouldBeTrue();
        second.GetProperty("ingredientAccuracy").ValueKind.ShouldNotBe(JsonValueKind.Undefined);
        AiCalls.ShouldBeGreaterThan(callsBefore);
        var list = (await GetJsonAsync($"{ModelsUrl}/{id}/tests", token)).GetProperty("items").EnumerateArray().ToArray();
        list.Select(i => i.GetProperty("featureKey").GetString()).ShouldBe(["translate-recipes", "classify-products"]);
        (await AuditRowsAsync("ai.model.test")).Count.ShouldBe(2);
        (await UsageRowsAsync()).ShouldContain(r => r.Tier == AiCallTier.Test && r.RequestedModel == Mistral && r.FeatureKey == "classify-products");
        (await UsageRowsAsync()).Where(r => r.Tier == AiCallTier.Test).ShouldAllBe(r => r.Source == AiCallSource.Api);
    }

    [Fact]
    public async Task ATestOfAnUnbuiltFeature_Is400_AndOfAnUnknownModel_Is404()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var id = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();

        using var unbuilt = await SendAsync(HttpMethod.Post, $"{ModelsUrl}/{id}/tests", token, new { featureKey = "web-recipe-search" });
        using var unknownModel = await SendAsync(HttpMethod.Post, $"{ModelsUrl}/{Guid.NewGuid()}/tests", token, new { featureKey = "classify-products" });

        await unbuilt.ShouldBeValidationProblemAsync();
        unknownModel.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheThirdTestRun_WithAPermitLimitOfTwo_Is429WithRetryAfter()
    {
        await StartAiAsync(Settings(("RateLimits:AiModelTest:PermitLimit", "2")));
        var token = await SuperAdminAsync();
        var id = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();

        await TestModelAsync(token, id, "classify-products");
        await TestModelAsync(token, id, "classify-recipes");
        using var third = await SendAsync(HttpMethod.Post, $"{ModelsUrl}/{id}/tests", token, new { featureKey = "classify-products" });

        third.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        third.Headers.RetryAfter.ShouldNotBeNull();
        (await WithDbAsync(db => db.AiModelTestRuns.CountAsync(Token))).ShouldBe(2);
    }

    [Fact]
    public async Task WithTheKillSwitchOn_ATestFails_WithAiUnavailable_AndMakesNoCall()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var id = (await AddModelAsync(token, Mistral)).GetProperty("id").GetGuid();
        var settings = (await GetJsonAsync(AiUrl + "/overview", token)).GetProperty("settings");
        await OkAsync(HttpMethod.Put, AiUrl + "/settings", token, KillSwitch(settings));
        var callsBefore = AiCalls;

        var result = await TestModelAsync(token, id, "classify-products");

        result.GetProperty("passed").GetBoolean().ShouldBeFalse();
        result.GetProperty("errorCode").GetString().ShouldBe("ai-unavailable");
        AiCalls.ShouldBe(callsBefore);
    }

    private static Dictionary<string, object?> KillSwitch(JsonElement settings)
    {
        var body = new Dictionary<string, object?>();
        foreach (var property in settings.EnumerateObject())
        {
            body[property.Name] = property.Name == "aiEnabled" ? false : property.Value;
        }

        return body;
    }

    // ---------------------------------------------------------------- catalogue

    [Fact]
    public async Task TheCatalogue_FiltersBySearchImageBatchAndTake_AndMarksRegisteredModels()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        await GetJsonAsync(AiUrl + "/overview", token);
        var gemmaId = await ModelIdAsync(token, Gemma);

        var all = await GetJsonAsync(AiUrl + "/catalogue?take=200", token);
        var search = await GetJsonAsync(AiUrl + "/catalogue?search=mistral", token);
        var images = await GetJsonAsync(AiUrl + "/catalogue?input=image&take=200", token);
        var batch = await GetJsonAsync(AiUrl + "/catalogue?batch=true&take=200", token);
        var noBatch = await GetJsonAsync(AiUrl + "/catalogue?batch=false&take=200", token);
        var take = await GetJsonAsync(AiUrl + "/catalogue?take=2", token);

        string[] Slugs(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()!)];
        all.GetProperty("total").GetInt32().ShouldBe(Slugs(all).Length);
        Slugs(all).ShouldContain(Mistral);
        Slugs(search).ShouldAllBe(s => s.Contains("mistral", StringComparison.OrdinalIgnoreCase));
        Slugs(search).ShouldNotBeEmpty();
        Slugs(images).ShouldContain("qwen/qwen3.5-vl-72b");
        Slugs(images).ShouldNotContain("vendor/legacy-text-8k");
        images.GetProperty("items").EnumerateArray().ShouldAllBe(i => i.GetProperty("capabilities").GetProperty("acceptsImages").GetBoolean());
        batch.GetProperty("items").EnumerateArray().ShouldAllBe(i => i.GetProperty("batchCapable").GetBoolean());
        noBatch.GetProperty("items").EnumerateArray().ShouldAllBe(i => !i.GetProperty("isBatchSlug").GetBoolean());
        Slugs(noBatch).ShouldNotContain(LunaBatch);
        Slugs(take).Length.ShouldBe(2);
        take.GetProperty("total").GetInt32().ShouldBeGreaterThan(2);

        var gemma = all.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("slug").GetString() == Gemma);
        gemma.GetProperty("registeredModelId").GetGuid().ShouldBe(gemmaId);
        var unregistered = all.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("slug").GetString() == Mistral);
        unregistered.GetProperty("registeredModelId").ValueKind.ShouldBe(JsonValueKind.Null);
        all.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("slug").GetString() == LunaBatch).GetProperty("isBatchSlug").GetBoolean().ShouldBeTrue();
    }

    [Theory]
    [InlineData("input=hologram")]
    [InlineData("take=0")]
    [InlineData("take=500")]
    public async Task TheCatalogue_RejectsBadFilters(string query)
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Get, AiUrl + "/catalogue?" + query, token);

        await response.ShouldBeValidationProblemAsync();
    }

    private static object UserRecipe(string title) => new
    {
        lang = "en",
        title,
        description = (string?)null,
        baseServings = 2,
        minutes = 20,
        prepMinutes = (int?)null,
        cookMinutes = (int?)null,
        difficulty = (string?)null,
        course = "starter",
        cuisine = (string?)null,
        ingredients = new[]
        {
            new { productId = ShoppingList.ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300 }, isOptional = false, note = (string?)null },
        },
        steps = new[] { "Cook it." },
        visibility = "private",
    };
}
