using NetArchTest.Rules;

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// Shop-hint drafting is an offline batch job (docs/smart-shopping-basket-plan.md T4): nothing on a request path, in particular
/// nothing behind <c>/me/shopping-basket</c>, may depend on <c>IShopHintDrafter</c> or its namespace.
/// </summary>
public sealed class ShopHintBoundaryTests
{
    private const string ShopHintNamespace = "FridgeFork.Application.Translation.ShopHints";

    [Fact]
    public void ShoppingBasketHandlers_DoNotDependOnTheShopHintDrafter()
    {
        var result = Types.InAssembly(Layers.Application)
            .That().ResideInNamespaceStartingWith("FridgeFork.Application.ShoppingBasket")
            .ShouldNot().HaveDependencyOn(ShopHintNamespace)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void ShoppingBasketNamespace_IsNotEmpty_SoTheRuleIsNotVacuous()
    {
        Types.InAssembly(Layers.Application).That().ResideInNamespaceStartingWith("FridgeFork.Application.ShoppingBasket")
            .GetTypes().ShouldNotBeEmpty();
    }

    [Fact]
    public void TheApiProject_DoesNotDependOnTheShopHintDrafter()
    {
        var result = Types.InAssembly(Layers.Api)
            .ShouldNot().HaveDependencyOn(ShopHintNamespace)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void ApplicationCodeOutsideTranslation_DoesNotReferenceTheShopHintDrafter()
    {
        // Application handlers (everything outside Translation) must not use it either.
        var result = Types.InAssembly(Layers.Application)
            .That().DoNotResideInNamespaceStartingWith("FridgeFork.Application.Translation")
            .ShouldNot().HaveDependencyOn(ShopHintNamespace)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }
}
