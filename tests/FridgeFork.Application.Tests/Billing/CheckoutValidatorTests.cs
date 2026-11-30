using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Users;

namespace FridgeFork.Application.Tests.Billing;

public sealed class CheckoutValidatorTests
{
    private readonly StartCheckoutRequestValidator _start = new();
    private readonly CheckoutQuoteRequestValidator _quote = new();

    private static StartCheckoutRequest Valid(PlanChoice plan = PlanChoice.ProYearly, PaymentMethodGroup group = PaymentMethodGroup.AutoRenew, string country = "FI", string wording = "2026-12-01") =>
        new(plan, group, country, true, wording);

    [Fact]
    public void AValidRequest_Passes()
    {
        _start.Validate(Valid()).IsValid.ShouldBeTrue();
        _quote.Validate(new CheckoutQuoteRequest(PlanChoice.PremiumMonthly, PaymentMethodGroup.AutoRenew, "bg")).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(PlanChoice.ProMonthly)]
    [InlineData(PlanChoice.PremiumMonthly)]
    public void Prepaid_OnAMonthlyPlan_IsRejected_WithTheDocumentedCode(PlanChoice plan)
    {
        var result = _start.Validate(Valid(plan, PaymentMethodGroup.Prepaid));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.ErrorCode == BillingProblemCodes.PrepaidYearlyOnly);
        _quote.Validate(new CheckoutQuoteRequest(plan, PaymentMethodGroup.Prepaid, "FI")).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData(PlanChoice.ProYearly)]
    [InlineData(PlanChoice.PremiumYearly)]
    public void Prepaid_OnAYearlyPlan_Passes(PlanChoice plan) =>
        _start.Validate(Valid(plan, PaymentMethodGroup.Prepaid)).IsValid.ShouldBeTrue();

    [Fact]
    public void TheFreePlan_IsNotPurchasable() => _start.Validate(Valid(PlanChoice.Free)).IsValid.ShouldBeFalse();

    [Theory]
    [InlineData("")]
    [InlineData("F")]
    [InlineData("FIN")]
    [InlineData("F1")]
    public void ABadCountry_IsRejected(string country) => _start.Validate(Valid(country: country)).IsValid.ShouldBeFalse();

    [Theory]
    [InlineData("")]
    [InlineData("123456789012345678901")]
    public void ABadWordingVersion_IsRejected(string wording) => _start.Validate(Valid(wording: wording)).IsValid.ShouldBeFalse();
}
