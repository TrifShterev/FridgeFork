using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>A company's VAT number: on the organization, on the provider's customer, and what it does to the VAT.</summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class VatNumberTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
    private Task<HttpResponseMessage> UpdateAsync(string superAdmin, Guid organizationId, string? vatNumber, string country = "DE", string language = "en") =>
        App.SendAsync(
            HttpMethod.Put,
            $"{OrganizationsUrl}/{organizationId}",
            new { name = "Acme GmbH", registryId = "R-" + organizationId.ToString("N")[..8], countryCode = country, vatNumber },
            superAdmin,
            headers: new Dictionary<string, string> { ["Accept-Language"] = language });

    private async Task UpdateOkAsync(string superAdmin, Guid organizationId, string? vatNumber)
    {
        using var response = await UpdateAsync(superAdmin, organizationId, vatNumber);
        await JsonOkAsync(response);
    }

    private Task<string?> StoredAsync(Guid organizationId) =>
        DbAsync(db => db.Organizations.Where(o => o.Id == organizationId).Select(o => o.VatNumber).SingleAsync(Token));

    private async Task<string[]> AtProviderAsync(Guid organizationId) =>
        [.. Fake.CustomerVatNumbers((await RowAsync(organizationId)).ProviderCustomerId!).Select(v => v.Value)];

    [Fact]
    public async Task CreateUpdateAndClear_StoreTheNormalizedNumber_AndAPutWithoutTheFieldRemovesIt()
    {
        var (_, superAdmin) = await StartAsync();

        using var created = await App.PostAsync(OrganizationsUrl, new { name = "Acme", registryId = "V-1", countryCode = "DE", vatNumber = " de 123.456-789 " }, superAdmin);
        var json = await JsonOkAsync(created, HttpStatusCode.Created);
        var id = json.GetProperty("id").GetGuid();
        json.GetProperty("vatNumber").GetString().ShouldBe("DE123456789");

        await UpdateOkAsync(superAdmin, id, "DE987654321");
        (await StoredAsync(id)).ShouldBe("DE987654321");

        using var without = await SendAsync(HttpMethod.Put, $"{OrganizationsUrl}/{id}", superAdmin, new { name = "Acme", registryId = "V-1", countryCode = "DE" });
        var cleared = await JsonOkAsync(without);
        (cleared.TryGetProperty("vatNumber", out var removed) && removed.ValueKind != JsonValueKind.Null).ShouldBeFalse();
        (await StoredAsync(id)).ShouldBeNull();
    }

    [Theory]
    [InlineData("en", "Expected form: DE123456789")]
    [InlineData("bg", "Очакван вид: DE123456789")]
    [InlineData("fi", "Odotettu muoto: DE123456789")]
    public async Task AWrongNumber_Is400OnVatNumber_InTheRequestLanguage(string language, string expected)
    {
        var (tenant, superAdmin) = await StartAsync();

        using var response = await UpdateAsync(superAdmin, tenant.OrganizationId, "FI12345678", language: language);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await TestApp.JsonAsync(response)).GetProperty("errors");
        errors.GetProperty("vatNumber")[0].GetString()!.ShouldContain(expected);
        (await StoredAsync(tenant.OrganizationId)).ShouldBeNull();
    }

    [Fact]
    public async Task TheCustomerAtTheProvider_GetsTheNumber_IsReplacedOnChange_AndCleared()
    {
        var (tenant, superAdmin) = await StartAsync("DE");
        await UpdateOkAsync(superAdmin, tenant.OrganizationId, "DE123456789");

        await SubscribeAsync(tenant.OrganizationId, superAdmin);

        (await AtProviderAsync(tenant.OrganizationId)).ShouldBe(["DE123456789"]);
        await UpdateOkAsync(superAdmin, tenant.OrganizationId, "DE987654321");
        (await AtProviderAsync(tenant.OrganizationId)).ShouldBe(["DE987654321"]);
        await UpdateOkAsync(superAdmin, tenant.OrganizationId, null);
        (await AtProviderAsync(tenant.OrganizationId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ANumberTypedAtCheckout_Stays_WhileFridgeForkHasNone()
    {
        var (tenant, superAdmin) = await StartAsync("DE");
        var sessionId = await SubscribeAsync(tenant.OrganizationId, superAdmin, vatNumber: "DE111222333");
        await CompleteAsync(sessionId, "end");

        using var rename = await SendAsync(HttpMethod.Put, $"{OrganizationsUrl}/{tenant.OrganizationId}", superAdmin, new { name = "Renamed", registryId = "V-9", countryCode = "DE" });
        await JsonOkAsync(rename);
        SessionIdOf(await FollowAsync(await SendLinkAsync(tenant.OrganizationId, superAdmin)));

        (await AtProviderAsync(tenant.OrganizationId)).ShouldBe(["DE111222333"]);
        (await StoredAsync(tenant.OrganizationId)).ShouldBeNull("what the company typed is not copied back");
    }

    [Theory]
    [InlineData("refused", HttpStatusCode.BadRequest)]
    [InlineData("down", HttpStatusCode.BadGateway)]
    public async Task WhenTheProviderDoesNotTakeTheNumber_NothingIsSaved(string what, HttpStatusCode expected)
    {
        var (tenant, superAdmin) = await StartAsync("DE");
        await UpdateOkAsync(superAdmin, tenant.OrganizationId, "DE123456789");
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        if (what == "down")
        {
            GatewayFault.Arm(nameof(IPaymentGateway.SetCustomerVatNumberAsync), () => new PaymentProviderException("down (test)"));
        }

        using var response = await UpdateAsync(superAdmin, tenant.OrganizationId, what == "down" ? "DE987654321" : FakePaymentGateway.RefusedVatNumber);

        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(expected, text);
        text.ShouldContain(what == "down" ? "payment-provider-error" : "vatNumber");
        (await StoredAsync(tenant.OrganizationId)).ShouldBe("DE123456789");
        (await AtProviderAsync(tenant.OrganizationId)).ShouldBe(["DE123456789"]);
    }

    [Theory]
    [InlineData("DE", "DE123456789", 0)]
    [InlineData("DE", null, 19)]
    [InlineData("FI", "FI12345678", 25.5)]
    [InlineData("US", null, 0)]
    public async Task TheNextInvoice_HasTheVatOfTheCountryAndTheNumber(string country, string? vatNumber, double rate)
    {
        var (tenant, superAdmin) = await StartAsync(country);
        if (vatNumber is not null)
        {
            using var update = await UpdateAsync(superAdmin, tenant.OrganizationId, vatNumber, country);
            await JsonOkAsync(update);
        }

        await SubscribeAsync(tenant.OrganizationId, superAdmin);

        using var response = await GetAsync(Business(tenant.OrganizationId), superAdmin);
        var dto = await JsonOkAsync(response);
        var net = dto.GetProperty("nextAmountNet").GetDecimal();
        net.ShouldBeGreaterThan(0m);
        dto.GetProperty("nextVatAmount").GetDecimal().ShouldBe(Math.Round(net * (decimal)rate / 100m, 2, MidpointRounding.AwayFromZero));
    }
}
