using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Kitchen;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// Start-up of the My Kitchen graph: every persistence port the kitchen needs is registered and every use case resolves
/// from a request scope of the running host (the development host also validates the container on build). A missing
/// registration fails here, at the first request scope, instead of on the first kitchen call.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenRegistrationTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    [Fact]
    public async Task EveryKitchenPort_ResolvesFromTheHost()
    {
        await StartSeededAsync();

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        services.GetRequiredService<IKitchenMenuStore>().ShouldNotBeNull();
        services.GetRequiredService<ICookbookStore>().ShouldNotBeNull();
        services.GetRequiredService<IMealPlanStore>().ShouldNotBeNull();
        services.GetRequiredService<IKitchenTargetReader>().ShouldNotBeNull();
        services.GetRequiredService<ISavedItemsStore>().ShouldNotBeNull();
        services.GetRequiredService<IUserContentEraser>().ShouldNotBeNull();
    }

    [Fact]
    public async Task EveryKitchenUseCase_ResolvesFromTheHost()
    {
        await StartSeededAsync();

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        services.GetRequiredService<SearchKitchenHandler>().ShouldNotBeNull();
        services.GetRequiredService<ListKitchenMenusHandler>().ShouldNotBeNull();
        services.GetRequiredService<GetKitchenMenuHandler>().ShouldNotBeNull();
        services.GetRequiredService<CreateKitchenMenuHandler>().ShouldNotBeNull();
        services.GetRequiredService<UpdateKitchenMenuHandler>().ShouldNotBeNull();
        services.GetRequiredService<DeleteKitchenMenuHandler>().ShouldNotBeNull();
        services.GetRequiredService<CreateCookbookHandler>().ShouldNotBeNull();
        services.GetRequiredService<UpdateCookbookHandler>().ShouldNotBeNull();
        services.GetRequiredService<AddRecipeToCookbookHandler>().ShouldNotBeNull();
        services.GetRequiredService<DeleteCookbookHandler>().ShouldNotBeNull();
        services.GetRequiredService<GetMealPlanHandler>().ShouldNotBeNull();
        services.GetRequiredService<AddMealPlanEntryHandler>().ShouldNotBeNull();
        services.GetRequiredService<UpdateMealPlanEntryHandler>().ShouldNotBeNull();
        services.GetRequiredService<DeleteMealPlanEntryHandler>().ShouldNotBeNull();
        services.GetRequiredService<AddMealPlanToShoppingListHandler>().ShouldNotBeNull();
    }
}
