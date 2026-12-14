using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Users;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// Self-service sign-up over the real API and SQL Server: <c>POST /auth/register</c> (a free <c>user</c>, signed in at
/// once, the Pro plan stored only as a request), the four consent rows, the audit row without personal data, duplicates,
/// the launch switch, the profile, the public prices and the 401 every new <c>/me</c> route gives guests.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class RegistrationTests(SqlServerFixture database) : AccountTestBase(database)
{
    // ---------------------------------------------------------------- the account

    [Fact]
    public async Task Register_CreatesAFreeUser_SignedInAtOnce_WithTheRequestedPlanAndAnUnconfirmedEmail()
    {
        await StartAccountAsync();
        var email = NewEmail();

        var registered = await RegisterAsync(email);

        var user = registered.User;
        user.GetProperty("roleLevel").GetString().ShouldBe("user");
        user.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ShouldBe(["User"]);
        user.GetProperty("email").GetString().ShouldBe(email);
        user.GetProperty("displayName").GetString().ShouldBe("Sign Up Tester");
        user.GetProperty("requestedPlan").GetString().ShouldBe("proYearly");
        user.GetProperty("planRequestedAt").ValueKind.ShouldBe(JsonValueKind.String);
        user.GetProperty("emailConfirmed").GetBoolean().ShouldBeFalse();
        user.GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        user.GetProperty("externalLogins").GetArrayLength().ShouldBe(0);
        user.GetProperty("twoFactorEnabled").GetBoolean().ShouldBeFalse();
        user.GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
        user.GetProperty("legalVersion").GetString().ShouldBe(CurrentLegalVersion);
        user.GetProperty("acceptedLegalVersion").GetString().ShouldBe(CurrentLegalVersion);
        user.GetProperty("avatar").GetProperty("kind").GetString().ShouldBe("preset");
        user.GetProperty("avatar").GetProperty("presetId").GetString().ShouldBe("tomato");
        var capabilities = user.GetProperty("capabilities");
        capabilities.GetProperty("canSaveRecipes").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("canSubmitRecipes").GetBoolean().ShouldBeFalse("writing recipes needs a confirmed e-mail");
        capabilities.GetProperty("canSearchCatalogue").GetBoolean().ShouldBeTrue("search is open to every signed-in user");
        capabilities.GetProperty("recipeSpinLimit").GetInt32().ShouldBe(1, "a Free account has one recipe spin a day");
        capabilities.GetProperty("savedRecipeLimit").GetInt32().ShouldBe(1, "a Free account keeps one saved recipe");
        capabilities.GetProperty("canManageRecipes").GetBoolean().ShouldBeFalse();

        var me = await MeAsync(registered.AccessToken);
        me.GetProperty("id").GetGuid().ShouldBe(registered.UserId);
        me.GetProperty("roleLevel").GetString().ShouldBe("user");
        me.GetProperty("requestedPlan").GetString().ShouldBe("proYearly");
        me.GetProperty("emailConfirmed").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Register_SetsTheHttpOnlyRefreshCookie_AndTheCookieRefreshesTheSession()
    {
        await StartAccountAsync();
        using var response = await PostRegisterAsync(RegisterBody(NewEmail()));

        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();

        cookie.HttpOnly.ShouldBeTrue();
        cookie.Secure.ShouldBeTrue();
        using var refreshed = await App.RefreshAsync(cookie.Value);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
    }

    [Fact]
    public async Task Register_ThenLogin_WithThePassword_Works()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        var session = await LoginAgainAsync(registered);

        session.AccessToken.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Register_StoresFourConsentRows_OnePerAgreement_WithTheDocumentVersion()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        var consents = await ConsentsOfAsync(registered.UserId);

        consents.Select(c => c.Kind).ShouldBe([ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy], ignoreOrder: true);
        consents.ShouldAllBe(c => c.DocumentVersion == CurrentLegalVersion);
        consents.ShouldAllBe(c => Math.Abs((c.AcceptedAt - DateTime.UtcNow).TotalMinutes) < 5);
    }

    [Fact]
    public async Task Register_AuditsUserRegistered_WithThePlanAndTheProvider_AndNoPersonalData()
    {
        await StartAccountAsync();
        var email = NewEmail();
        var registered = await RegisterAsync(email);

        var audit = (await App.AuditAsync("user.registered")).ShouldHaveSingleItem();

        audit.ActorId.ShouldBe(registered.UserId);
        audit.TargetType.ShouldBe("User");
        audit.TargetId.ShouldBe(registered.UserId.ToString());
        var details = JsonDocument.Parse(audit.DetailsJson.ShouldNotBeNull()).RootElement;
        details.GetProperty("plan").GetString().ShouldBe("proYearly");
        details.GetProperty("provider").GetString().ShouldBe("password");
        var everything = audit.DetailsJson + audit.TargetId + audit.TargetType + audit.Action;
        everything.ShouldNotContain(email);
        everything.ShouldNotContain("1234567");
        everything.ShouldNotContain("Sign Up Tester");
        everything.ShouldNotContain(StrongPassword);
        (await App.AuditAsync("auth.login")).ShouldHaveSingleItem().DetailsJson.ShouldNotBeNull().ShouldContain("register");
    }

    [Fact]
    public async Task Register_NormalisesThePhoneAndTheCountry_AndKeepsTheOptionalFieldsNull()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        using var profile = await App.GetAsync("/api/v1/me/profile", registered.AccessToken);

        profile.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(profile);
        json.GetProperty("phone").GetString().ShouldBe("+359881234567");
        json.GetProperty("countryCode").GetString().ShouldBe("BG");
        json.GetProperty("city").GetString().ShouldBe("Sofia");
        json.GetProperty("addressLine").ValueKind.ShouldBe(JsonValueKind.Null);
        json.GetProperty("postCode").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("free", "none")]
    [InlineData("proMonthly", "proMonthly")]
    [InlineData("proYearly", "proYearly")]
    public async Task EachPlan_IsStored_AsARequest_AndNeverAsProAccess(string plan, string stored)
    {
        await StartAccountAsync();

        var registered = await RegisterAsync(change: body => body["plan"] = plan);

        registered.User.GetProperty("requestedPlan").GetString().ShouldBe(stored);
        registered.User.GetProperty("roleLevel").GetString().ShouldBe("user");
        registered.User.GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
        if (plan == "free")
        {
            registered.User.GetProperty("planRequestedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task Register_WithoutAPreset_GivesTheInitialAvatar()
    {
        await StartAccountAsync();

        var registered = await RegisterAsync(change: body => body["avatarPresetId"] = null);

        registered.User.GetProperty("avatar").GetProperty("kind").GetString().ShouldBe("none");
    }

    [Theory]
    [InlineData("bg")]
    [InlineData("en")]
    [InlineData("fi")]
    public async Task Register_RemembersTheLanguage(string language)
    {
        await StartAccountAsync();

        var registered = await RegisterAsync(language: language);

        (await StoredUserAsync(registered.UserId)).PreferredLanguage.ShouldNotBeNull().ToString().ToLowerInvariant().ShouldBe(language);
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task ADuplicateEmail_Is409EmailTaken_EvenWithAnotherCase_AndCreatesNothing()
    {
        await StartAccountAsync();
        var first = await RegisterAsync();

        using var duplicate = await PostRegisterAsync(RegisterBody(first.Email));
        using var otherCase = await PostRegisterAsync(RegisterBody(first.Email.ToUpperInvariant()));

        foreach (var response in new[] { duplicate, otherCase })
        {
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            problem.GetProperty("code").GetString().ShouldBe("email-taken");
            TestApp.RefreshCookieOf(response).ShouldBeNull();
        }

        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(1);
        (await WithDbAsync(db => Task.FromResult(db.UserConsents.Count()))).ShouldBe(4, "a refused sign-up writes no consent rows");
        (await App.AuditAsync("user.registered")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ABodyWithEveryFieldWrong_Is400Validation_NamingEachField()
    {
        await StartAccountAsync();
        var body = RegisterBody(NewEmail(), password: "short");
        body["phone"] = "abc";
        body["avatarPresetId"] = "pizza";
        body["consents"] = Consents(terms: false, conduct: false, contentLicence: false, privacy: false, version: "old");

        using var response = await PostRegisterAsync(body);

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldContain("password");
        fields.ShouldContain("phone");
        fields.ShouldContain("avatarPresetId");
        fields.ShouldContain("consents.terms");
        fields.ShouldContain("consents.conduct");
        fields.ShouldContain("consents.contentLicence");
        fields.ShouldContain("consents.privacy");
        fields.ShouldContain("consents.version");
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
    }

    [Theory]
    [InlineData("terms")]
    [InlineData("conduct")]
    [InlineData("contentLicence")]
    [InlineData("privacy")]
    public async Task EachConsentIsRequiredOnItsOwn(string missing)
    {
        await StartAccountAsync();
        var body = RegisterBody(NewEmail());
        var consents = Consents();
        consents[missing] = false;
        body["consents"] = consents;

        using var response = await PostRegisterAsync(body);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe([$"consents.{missing}"]);
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
    }

    [Fact]
    public async Task ATurnstileTokenIsRequired()
    {
        await StartAccountAsync();
        var body = RegisterBody(NewEmail());
        body["turnstileToken"] = "";

        using var response = await PostRegisterAsync(body);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("turnstileToken");
    }

    [Fact]
    public async Task BeforeLaunch_Register_Is403Prelaunch_AndCreatesNothing_ButThePricesStayPublic()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["Launch:Public"] = "false" });

        using var response = await PostRegisterAsync(RegisterBody(NewEmail()));
        using var plans = await App.GetAsync("/api/v1/plans");
        using var providers = await App.GetAsync("/api/v1/auth/providers");

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
        plans.StatusCode.ShouldBe(HttpStatusCode.OK);
        providers.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AFailedConfirmationEmail_NeverFailsTheSignUp()
    {
        await StartAccountAsync();
        App.Emails.Fail = true;

        var registered = await RegisterAsync();

        registered.UserId.ShouldNotBe(Guid.Empty);
        App.Emails.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Register_IsRateLimited_PerIp()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["RateLimits:Auth:PermitLimit"] = "2" });

        using var first = await PostRegisterAsync(RegisterBody(NewEmail()));
        using var second = await PostRegisterAsync(RegisterBody(NewEmail()));
        using var third = await PostRegisterAsync(RegisterBody(NewEmail()));

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
    }

    [Theory]
    [InlineData("phone", "+359881234567\n")]
    [InlineData("countryCode", "bg\n")]
    public async Task ATrailingNewlineInThePhoneOrTheCountry_Is400(string field, string value)
    {
        await StartAccountAsync();
        var body = RegisterBody(NewEmail());
        body[field] = value;

        using var response = await PostRegisterAsync(body);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe([field]);
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
    }

    // The country is required at sign-up: omitted, null, empty, blank, one letter, three letters, digits, trailing newline.
    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("B", false)]
    [InlineData("BGR", false)]
    [InlineData("1G", false)]
    [InlineData("bg\n", false)]
    public async Task Register_NeedsAValidCountry_Else400_AndNoAccountIsCreated(string? country, bool omit)
    {
        await StartAccountAsync();
        var body = RegisterBody(NewEmail());
        if (omit)
        {
            body.Remove("countryCode");
        }
        else
        {
            body["countryCode"] = country;
        }

        using var response = await PostRegisterAsync(body);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["countryCode"]);
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
    }

    [Fact]
    public async Task Register_WithALowerCaseCountry_StoresItUpperCase()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync(change: body => body["countryCode"] = "fi");

        (await StoredUserAsync(registered.UserId)).CountryCode.ShouldBe("FI");
    }

    [Fact]
    public async Task TheProfile_StillAcceptsANullCountry_AfterSignUp()
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();

        using var put = await PutAsync(
            "/api/v1/me/profile",
            new { displayName = "Ann", phone = "+359881234567", addressLine = (string?)null, city = (string?)null, postCode = (string?)null, countryCode = (string?)null },
            ann.AccessToken);

        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(put)).GetProperty("countryCode").ValueKind.ShouldBe(JsonValueKind.Null);
        (await StoredUserAsync(ann.UserId)).CountryCode.ShouldBeNull();
    }

    [Theory]
    [InlineData("phone", "+359881234567\n")]
    [InlineData("countryCode", "bg\n")]
    public async Task ATrailingNewlineInTheProfile_Is400(string field, string value)
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();
        var body = new Dictionary<string, object?> { ["displayName"] = "Ann", ["phone"] = "+359881234567", ["addressLine"] = null, ["city"] = null, ["postCode"] = null, ["countryCode"] = "BG" };
        body[field] = value;

        using var response = await PutAsync("/api/v1/me/profile", body, ann.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe([field]);
    }

    // ---------------------------------------------------------------- guests

    [Fact]
    public async Task AGuest_GetsA401_OnMe()
    {
        await StartAccountAsync();

        using var response = await App.GetAsync("/api/v1/me");

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("GET", "/api/v1/me/profile")]
    [InlineData("PUT", "/api/v1/me/profile")]
    [InlineData("PUT", "/api/v1/me/plan-request")]
    [InlineData("PUT", "/api/v1/me/avatar/preset")]
    [InlineData("DELETE", "/api/v1/me/avatar")]
    [InlineData("POST", "/api/v1/me/email/confirm/resend")]
    [InlineData("POST", "/api/v1/me/2fa/start")]
    [InlineData("POST", "/api/v1/me/2fa/confirm")]
    [InlineData("POST", "/api/v1/me/2fa/disable")]
    [InlineData("POST", "/api/v1/me/2fa/recovery-codes")]
    public async Task EveryNewMeRoute_Is401ForAGuest(string method, string path)
    {
        await StartAccountAsync();

        using var response = await App.SendAsync(new HttpMethod(method), path, new { });

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    // ---------------------------------------------------------------- the profile

    [Fact]
    public async Task TheProfile_CanBeChanged_AndOnlyTheCallersIsTouched()
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();
        var bob = await RegisterAsync();

        using var put = await PutAsync(
            "/api/v1/me/profile",
            new { displayName = "Ann Two", phone = "0888 123 456", addressLine = "Main 1", city = (string?)null, postCode = "1000", countryCode = "fi" },
            ann.AccessToken);

        put.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(put);
        json.GetProperty("displayName").GetString().ShouldBe("Ann Two");
        json.GetProperty("phone").GetString().ShouldBe("0888123456");
        json.GetProperty("countryCode").GetString().ShouldBe("FI");
        json.GetProperty("city").ValueKind.ShouldBe(JsonValueKind.Null);
        using var bobsProfile = await App.GetAsync("/api/v1/me/profile", bob.AccessToken);
        (await TestApp.JsonAsync(bobsProfile)).GetProperty("displayName").GetString().ShouldBe("Sign Up Tester");
    }

    [Fact]
    public async Task AnInvalidProfile_Is400_AndChangesNothing()
    {
        await StartAccountAsync();
        var ann = await RegisterAsync();

        using var put = await PutAsync("/api/v1/me/profile", new { displayName = "", phone = "abc", addressLine = (string?)null, city = (string?)null, postCode = (string?)null, countryCode = "B" }, ann.AccessToken);

        (await put.ShouldBeValidationProblemAsync()).ShouldBe(["displayName", "phone", "countryCode"], ignoreOrder: true);
        (await StoredUserAsync(ann.UserId)).DisplayName.ShouldBe("Sign Up Tester");
    }

    // ---------------------------------------------------------------- the prices

    [Fact]
    public async Task Plans_ArePublic_WithTheGrossPrices_AndRevalidatedEveryTime()
    {
        await StartAccountAsync();

        using var response = await App.GetAsync("/api/v1/plans");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cache = response.Header("Cache-Control").ShouldNotBeNull();
        cache.ShouldContain("private");
        cache.ShouldContain("no-cache");
        cache.ShouldNotContain("max-age");
        var vary = string.Join(",", response.Headers.Vary);
        vary.ShouldContain("Authorization", Case.Insensitive);
        vary.ShouldContain("Accept-Language", Case.Insensitive);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("currency").GetString().ShouldBe("EUR");
        json.GetProperty("proMonthly").GetProperty("price").GetDecimal().ShouldBe(4.99m);
        json.GetProperty("proMonthly").GetProperty("period").GetString().ShouldBe("month");
        json.GetProperty("proYearly").GetProperty("price").GetDecimal().ShouldBe(49.99m);
        json.GetProperty("proYearly").GetProperty("monthlyEquivalent").GetDecimal().ShouldBe(4.17m);
        json.GetProperty("proYearly").GetProperty("savePercent").GetInt32().ShouldBe(17);
        json.GetProperty("proYearly").GetProperty("period").GetString().ShouldBe("year");
    }

    [Fact]
    public async Task Plans_FollowTheConfiguration_NotAHardCodedPrice()
    {
        await StartAccountAsync(new Dictionary<string, string?>
        {
            ["Plans:Regions:Europe:Pro:Monthly"] = "10",
            ["Plans:Regions:Europe:Pro:Yearly"] = "96",
            ["Plans:Currency"] = "BGN",
        });

        using var response = await App.GetAsync("/api/v1/plans");

        var json = await TestApp.JsonAsync(response);
        json.GetProperty("currency").GetString().ShouldBe("BGN");
        json.GetProperty("proMonthly").GetProperty("price").GetDecimal().ShouldBe(10m);
        json.GetProperty("proYearly").GetProperty("price").GetDecimal().ShouldBe(96m);
        json.GetProperty("proYearly").GetProperty("monthlyEquivalent").GetDecimal().ShouldBe(8m);
        json.GetProperty("proYearly").GetProperty("savePercent").GetInt32().ShouldBe(20);
    }
}
