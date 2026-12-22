using System.Text.Json;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Nutrition;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using Microsoft.Extensions.Logging.Abstractions;
using static FridgeFork.Application.Tests.Nutrition.Review.NutritionReviewData;

namespace FridgeFork.Application.Tests.Nutrition.Review;

/// <summary>
/// The pure review rules (<c>NutritionReviewChanges</c> is internal), exercised through the public handlers over an in-memory store:
/// confirm per status, change food, no match, reset, unit weights, bulk, audit rows, stale marking.
/// </summary>
public sealed class NutritionReviewHandlerTests
{
    private static readonly Guid P = Guid.Parse("11111111-0000-0000-0000-000000000001");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class Rig
    {
        public Rig()
        {
            Store = new InMemoryReviewStore();
            Recipes = new FakeRecipeNutrition();
            Writer = new NutritionReviewWriter(Recipes, new Clock(), NullLogger<NutritionReviewWriter>.Instance, Store);
            Foods = new FakeFoodSearch(Store);
        }

        public InMemoryReviewStore Store { get; }

        public FakeRecipeNutrition Recipes { get; }

        public NutritionReviewWriter Writer { get; }

        public FakeFoodSearch Foods { get; }

        public AdminCaller Caller { get; } = new();

        public FoodDetailRecord AddFood(bool retired = false, bool flagged = false, decimal? kcal = 50m)
        {
            var food = Food(retired: retired, flagged: flagged, kcal: kcal);
            Store.Foods[food.Summary.FoodId] = food;
            return food;
        }

        public NutritionReviewProduct AddProduct(Guid id, NutritionProfileRecord? profile, FoodDetailRecord? food = null, params UnitWeightRecord[] weights) =>
            Store.Add(Product(id, profile, food, weights));

        public static string V(NutritionReviewProduct p) => p.Profile is null ? null! : NutritionRowVersion.Encode(p.Profile.RowVersion);

        public Task<NutritionProductStateResponse> Confirm(Guid id, string? version) =>
            new ConfirmNutritionMatchHandler(Caller, Writer).HandleAsync(new NutritionReviewCommand(id, version), Token);
    }

    // ---- confirm ----

    [Fact]
    public async Task Confirm_ASuggestedFood_BecomesConfirmed_KeepsTheMethod_StampsTheReviewer()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested, NutritionMatchMethod.Ai), food);

        var result = await rig.Confirm(P, Rig.V(product));

        result.Product.Profile.Status.ShouldBe(NutritionMatchStatus.Confirmed);
        result.Product.Profile.Method.ShouldBe(NutritionMatchMethod.Ai);
        result.Product.IsDone.ShouldBeTrue();
        var write = rig.Store.Writes.Single();
        write.Profile.ReviewedBy.ShouldBe(rig.Caller.UserId);
        write.Profile.ReviewedAt.ShouldNotBeNull();
        write.UnitWeights.ShouldBeNull();
        result.RecipesMarkedStale.ShouldBe(7);
        rig.Recipes.Marked.Single().ShouldBe([P]);
    }

    [Fact]
    public async Task Confirm_AnAlreadyConfirmedFood_IsAcceptedAgain()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, reviewedAt: DateTime.UtcNow), food);

        (await rig.Confirm(P, Rig.V(product))).Product.Profile.Status.ShouldBe(NutritionMatchStatus.Confirmed);
    }

    [Fact]
    public async Task Confirm_ANoMatch_BecomesAReviewedNoMatch_WithMethodAdmin()
    {
        var rig = new Rig();
        var product = rig.AddProduct(P, Profile(null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai));

        var result = await rig.Confirm(P, Rig.V(product));

        result.Product.Profile.Status.ShouldBe(NutritionMatchStatus.NoMatch);
        result.Product.Profile.Method.ShouldBe(NutritionMatchMethod.Admin);
        result.Product.Profile.IsReviewed.ShouldBeTrue();
        result.Product.IsDone.ShouldBeTrue();
    }

    [Fact]
    public async Task Confirm_UnmatchedOrNoProfile_Is409NothingToConfirm()
    {
        var rig = new Rig();
        var withProfile = rig.AddProduct(P, Profile(null, NutritionMatchStatus.Unmatched, null));
        var other = Guid.Parse("11111111-0000-0000-0000-000000000002");
        rig.AddProduct(other, null);

        var a = await Should.ThrowAsync<StateConflictException>(() => rig.Confirm(P, Rig.V(withProfile)));
        var b = await Should.ThrowAsync<StateConflictException>(() => rig.Confirm(other, null));

        a.Code.ShouldBe(NutritionReviewProblemCodes.NothingToConfirm);
        b.Code.ShouldBe("nutrition-nothing-to-confirm");
        rig.Store.Writes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, false, 50)]
    [InlineData(false, true, 50)]
    [InlineData(false, false, null)]
    public async Task Confirm_AnUnusableFood_Is409(bool retired, bool flagged, int? kcal)
    {
        var rig = new Rig();
        var food = rig.AddFood(retired, flagged, kcal);
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested), food);

        var ex = await Should.ThrowAsync<StateConflictException>(() => rig.Confirm(P, Rig.V(product)));

        ex.Code.ShouldBe(NutritionReviewProblemCodes.FoodUnusable);
        rig.Store.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirm_AStaleVersion_Is412_AndANullVersionForAnExistingProfileToo()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested), food);

        await Should.ThrowAsync<ConcurrencyConflictException>(() => rig.Confirm(P, NutritionRowVersion.Encode([9, 9, 9, 9])));
        await Should.ThrowAsync<ConcurrencyConflictException>(() => rig.Confirm(P, null));
        rig.Store.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirm_AProfileThatAppearedAfterTheReviewerSawNone_Is412()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested), food);

        // the reviewer saw "no profile" (null) but one exists now
        await Should.ThrowAsync<ConcurrencyConflictException>(() => rig.Confirm(P, null));
    }

    [Fact]
    public async Task UnknownProduct_Is404()
    {
        var rig = new Rig();

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Confirm(Guid.NewGuid(), null));
    }

    [Fact]
    public async Task StaleMarkingFailing_DoesNotFailTheReview()
    {
        var rig = new Rig { Recipes = { Throw = true } };
        var food = rig.AddFood();
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested), food);

        var result = await rig.Confirm(P, Rig.V(product));

        result.RecipesMarkedStale.ShouldBeNull();
        result.Product.Profile.Status.ShouldBe(NutritionMatchStatus.Confirmed);
    }

    // ---- audit ----

    [Fact]
    public async Task EveryAction_WritesOneAuditRowInTheSameWrite()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy, density: 0.9m, densitySource: DensitySource.Portion), food);

        await rig.Confirm(P, Rig.V(product));

        var audit = rig.Store.Writes.Single().Audit;
        audit.Action.ShouldBe(AuditActions.NutritionProductReviewed);
        (audit.TargetType, audit.TargetId, audit.ActorId, audit.Ip).ShouldBe(("Product", P.ToString(), rig.Caller.UserId, "10.0.0.1"));
        using var doc = JsonDocument.Parse(audit.DetailsJson!);
        doc.RootElement.GetProperty("change").GetString().ShouldBe("confirm");
        doc.RootElement.GetProperty("before").GetProperty("status").GetString().ShouldBe("Suggested");
        doc.RootElement.GetProperty("after").GetProperty("status").GetString().ShouldBe("Confirmed");
        doc.RootElement.TryGetProperty("bulk", out _).ShouldBeFalse();
    }

    // ---- change food ----

    private static UnitWeightRecord W(Unit unit, UnitWeightSource source, UnitWeightStatus status, decimal grams = 50m) =>
        new(unit, grams, source, status, null, null);

    [Fact]
    public async Task ChangeFood_ToANewFood_DropsThePortionDensity_AndSuggestedPortionWeightsOnly()
    {
        var rig = new Rig();
        var oldFood = rig.AddFood();
        var newFood = rig.AddFood();
        var product = rig.AddProduct(
            P,
            Profile(oldFood.Summary.FoodId, NutritionMatchStatus.Suggested, density: 0.8m, densitySource: DensitySource.Portion),
            oldFood,
            W(Unit.Piece, UnitWeightSource.Portion, UnitWeightStatus.Suggested),
            W(Unit.Clove, UnitWeightSource.Portion, UnitWeightStatus.Confirmed),
            W(Unit.Glass, UnitWeightSource.Admin, UnitWeightStatus.Confirmed),
            W(Unit.Pinch, UnitWeightSource.TypicalPack, UnitWeightStatus.Suggested));

        var result = await new ChangeNutritionFoodHandler(rig.Caller, rig.Writer, rig.Foods)
            .HandleAsync(new ChangeNutritionFoodCommand(P, new ChangeNutritionFoodRequest(Rig.V(product), newFood.Summary.FoodId)), Token);

        var p = result.Product.Profile;
        (p.Status, p.Method).ShouldBe((NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin));
        p.MatchScore.ShouldBeNull();
        p.AiConfidence.ShouldBeNull();
        p.AiReason.ShouldBeNull();
        p.DensityGPerMl.ShouldBeNull();
        result.UnitWeights.Select(w => w.Unit).Order().ShouldBe(new[] { Unit.Pinch, Unit.Clove, Unit.Glass }.Order());
        result.Product.Food!.FoodId.ShouldBe(newFood.Summary.FoodId);
    }

    [Fact]
    public async Task ChangeFood_ToTheSameFood_KeepsDensityAndWeights()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(
            P,
            Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested, density: 0.8m, densitySource: DensitySource.Portion),
            food,
            W(Unit.Piece, UnitWeightSource.Portion, UnitWeightStatus.Suggested));

        var result = await new ChangeNutritionFoodHandler(rig.Caller, rig.Writer, rig.Foods)
            .HandleAsync(new ChangeNutritionFoodCommand(P, new ChangeNutritionFoodRequest(Rig.V(product), food.Summary.FoodId)), Token);

        result.Product.Profile.DensityGPerMl.ShouldBe(0.8m);
        result.UnitWeights.ShouldHaveSingleItem();
        rig.Store.Writes.Single().UnitWeights.ShouldBeNull();
    }

    [Fact]
    public async Task ChangeFood_KeepsAnAdminDensity()
    {
        var rig = new Rig();
        var oldFood = rig.AddFood();
        var newFood = rig.AddFood();
        var product = rig.AddProduct(P, Profile(oldFood.Summary.FoodId, NutritionMatchStatus.Confirmed, density: 1.1m, densitySource: DensitySource.Admin), oldFood);

        var result = await new ChangeNutritionFoodHandler(rig.Caller, rig.Writer, rig.Foods)
            .HandleAsync(new ChangeNutritionFoodCommand(P, new ChangeNutritionFoodRequest(Rig.V(product), newFood.Summary.FoodId)), Token);

        result.Product.Profile.DensityGPerMl.ShouldBe(1.1m);
        result.Product.Profile.DensitySource.ShouldBe(DensitySource.Admin);
    }

    [Fact]
    public async Task ChangeFood_UnknownFood_IsAValidationError_AndAnUnusableOneIs409()
    {
        var rig = new Rig();
        var product = rig.AddProduct(P, null);
        var retired = rig.AddFood(retired: true);
        var handler = new ChangeNutritionFoodHandler(rig.Caller, rig.Writer, rig.Foods);

        var unknown = await Should.ThrowAsync<FluentValidation.ValidationException>(() =>
            handler.HandleAsync(new ChangeNutritionFoodCommand(P, new ChangeNutritionFoodRequest(null, Guid.NewGuid())), Token));
        var unusable = await Should.ThrowAsync<StateConflictException>(() =>
            handler.HandleAsync(new ChangeNutritionFoodCommand(P, new ChangeNutritionFoodRequest(null, retired.Summary.FoodId)), Token));

        unknown.Errors.Single().PropertyName.ShouldBe("foodId");
        unusable.Code.ShouldBe(NutritionReviewProblemCodes.FoodUnusable);
        product.ShouldNotBeNull();
    }

    // ---- no match / reset / negligible / density ----

    [Fact]
    public async Task NoMatch_ClearsTheFoodAndScore_KeepsTheAiNote_ByAdmin()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested, NutritionMatchMethod.Ai), food);

        var result = await new MarkNutritionNoMatchHandler(rig.Caller, rig.Writer).HandleAsync(new NutritionReviewCommand(P, Rig.V(product)), Token);

        var p = result.Product.Profile;
        (p.Status, p.Method, p.MatchScore, p.IsReviewed).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, null, true));
        p.AiReason.ShouldBe("because");
        result.Product.Food.ShouldBeNull();
    }

    [Fact]
    public async Task Reset_GoesBackToUnmatched_KeepingNegligibleDensityAndWeights()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(
            P,
            Profile(food.Summary.FoodId, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, negligible: true, density: 0.9m, densitySource: DensitySource.Admin, reviewedAt: DateTime.UtcNow),
            food,
            W(Unit.Piece, UnitWeightSource.Admin, UnitWeightStatus.Confirmed));

        var result = await new ResetNutritionMatchHandler(rig.Caller, rig.Writer).HandleAsync(new NutritionReviewCommand(P, Rig.V(product)), Token);

        var p = result.Product.Profile;
        (p.Status, p.Method, p.MatchScore, p.AiConfidence, p.AiReason, p.IsReviewed).ShouldBe((NutritionMatchStatus.Unmatched, null, null, null, null, false));
        (p.IsNegligible, p.DensityGPerMl, p.DensitySource).ShouldBe((true, 0.9m, DensitySource.Admin));
        result.UnitWeights.ShouldHaveSingleItem();
        result.Product.Food.ShouldBeNull();
        rig.Store.Writes.Single().Profile.ReviewedBy.ShouldBeNull();
    }

    [Fact]
    public async Task Reset_AndOtherReviewActions_KeepThePortionPerServing()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(
            P,
            Profile(food.Summary.FoodId, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, reviewedAt: DateTime.UtcNow) with { PortionGramsPerServing = 175m, DefaultAmountGrams = 30m },
            food);

        await new ResetNutritionMatchHandler(rig.Caller, rig.Writer).HandleAsync(new NutritionReviewCommand(P, Rig.V(product)), Token);
        var reset = rig.Store.Writes.Last().Profile;
        reset.MatchStatus.ShouldBe(NutritionMatchStatus.Unmatched);
        reset.PortionGramsPerServing.ShouldBe(175m);
        reset.DefaultAmountGrams.ShouldBe(30m);

        var fresh = rig.Store.Writes.Count;
        await new MarkNutritionNoMatchHandler(rig.Caller, rig.Writer).HandleAsync(new NutritionReviewCommand(P, Rig.V(rig.Store.Current(P))), Token);
        rig.Store.Writes.Count.ShouldBe(fresh + 1);
        rig.Store.Writes.Last().Profile.PortionGramsPerServing.ShouldBe(175m);
    }

    [Fact]
    public async Task Negligible_And_Density_TouchOnlyTheirOwnColumns()
    {
        var rig = new Rig();
        var food = rig.AddFood();
        var product = rig.AddProduct(P, Profile(food.Summary.FoodId, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy), food);

        var a = await new SetNutritionNegligibleHandler(rig.Caller, rig.Writer)
            .HandleAsync(new SetNutritionNegligibleCommand(P, new SetNutritionNegligibleRequest(Rig.V(product), true)), Token);
        a.Product.Profile.IsNegligible.ShouldBeTrue();
        a.Product.Profile.Status.ShouldBe(NutritionMatchStatus.Suggested);
        a.Product.Profile.IsReviewed.ShouldBeFalse();
        a.Product.IsDone.ShouldBeTrue();

        var b = await new SetNutritionDensityHandler(rig.Caller, rig.Writer)
            .HandleAsync(new SetNutritionDensityCommand(P, new SetNutritionDensityRequest(a.Product.RowVersion, 0.85m)), Token);
        (b.Product.Profile.DensityGPerMl, b.Product.Profile.DensitySource).ShouldBe((0.85m, DensitySource.Admin));

        var c = await new SetNutritionDensityHandler(rig.Caller, rig.Writer)
            .HandleAsync(new SetNutritionDensityCommand(P, new SetNutritionDensityRequest(b.Product.RowVersion, null)), Token);
        (c.Product.Profile.DensityGPerMl, c.Product.Profile.DensitySource).ShouldBe((null, null));
    }

    // ---- unit weights ----

    [Fact]
    public async Task UnitWeight_AddEditConfirmDelete_AndThe404s()
    {
        var rig = new Rig();
        var product = rig.AddProduct(P, Profile(null, NutritionMatchStatus.Unmatched, null),
            null, W(Unit.Clove, UnitWeightSource.Portion, UnitWeightStatus.Suggested, 5m));
        var save = new SaveNutritionUnitWeightHandler(rig.Caller, rig.Writer);
        var delete = new DeleteNutritionUnitWeightHandler(rig.Caller, rig.Writer);

        // add
        var added = await save.HandleAsync(new SaveNutritionUnitWeightCommand(P, Unit.Piece, new SaveNutritionUnitWeightRequest(Rig.V(product), 120m)), Token);
        added.UnitWeights.Single(w => w.Unit == Unit.Piece).ShouldSatisfyAllConditions(
            w => w.GramsPerUnit.ShouldBe(120m),
            w => w.Source.ShouldBe(UnitWeightSource.Admin),
            w => w.Status.ShouldBe(UnitWeightStatus.Confirmed));
        added.UnitWeights.Single(w => w.Unit == Unit.Clove).Status.ShouldBe(UnitWeightStatus.Suggested);

        // confirm the stored suggestion as it is
        var confirmed = await save.HandleAsync(new SaveNutritionUnitWeightCommand(P, Unit.Clove, new SaveNutritionUnitWeightRequest(added.Product.RowVersion, null)), Token);
        confirmed.UnitWeights.Single(w => w.Unit == Unit.Clove).ShouldSatisfyAllConditions(
            w => w.GramsPerUnit.ShouldBe(5m),
            w => w.Status.ShouldBe(UnitWeightStatus.Confirmed),
            w => w.Source.ShouldBe(UnitWeightSource.Portion));

        // edit
        var edited = await save.HandleAsync(new SaveNutritionUnitWeightCommand(P, Unit.Piece, new SaveNutritionUnitWeightRequest(confirmed.Product.RowVersion, 130m)), Token);
        edited.UnitWeights.Single(w => w.Unit == Unit.Piece).GramsPerUnit.ShouldBe(130m);

        // 404: confirm a unit that has no weight, delete a unit that has none
        await Should.ThrowAsync<EntityNotFoundException>(() =>
            save.HandleAsync(new SaveNutritionUnitWeightCommand(P, Unit.Glass, new SaveNutritionUnitWeightRequest(edited.Product.RowVersion, null)), Token));
        await Should.ThrowAsync<EntityNotFoundException>(() =>
            delete.HandleAsync(new DeleteNutritionUnitWeightCommand(P, Unit.Glass, edited.Product.RowVersion), Token));

        // delete
        var deleted = await delete.HandleAsync(new DeleteNutritionUnitWeightCommand(P, Unit.Piece, edited.Product.RowVersion), Token);
        deleted.UnitWeights.Select(w => w.Unit).ShouldBe([Unit.Clove]);
        rig.Store.Writes.Select(w => w.Audit.Action).ShouldAllBe(a => a == AuditActions.NutritionProductReviewed);
        rig.Store.Writes.Count.ShouldBe(4);
    }

    // ---- bulk ----

    [Fact]
    public async Task Bulk_AMixOfConfirmedNotFoundSkippedAndConflict()
    {
        var rig = new Rig();
        var good = rig.AddFood();
        var bad = rig.AddFood(retired: true);
        var ids = Enumerable.Range(1, 8).Select(i => Guid.Parse($"22222222-0000-0000-0000-00000000000{i}")).ToArray();
        var confirmable = rig.AddProduct(ids[0], Profile(good.Summary.FoodId, NutritionMatchStatus.Suggested, version: [1, 0, 0, 0]), good);
        var aiNone = rig.AddProduct(ids[1], Profile(null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai, version: [2, 0, 0, 0]));
        var reviewedNone = rig.AddProduct(ids[2], Profile(null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, reviewedAt: DateTime.UtcNow, version: [3, 0, 0, 0]));
        var confirmedAlready = rig.AddProduct(ids[3], Profile(good.Summary.FoodId, NutritionMatchStatus.Confirmed, reviewedAt: DateTime.UtcNow, version: [4, 0, 0, 0]), good);
        var unmatched = rig.AddProduct(ids[4], Profile(null, NutritionMatchStatus.Unmatched, null, version: [5, 0, 0, 0]));
        var unusable = rig.AddProduct(ids[5], Profile(bad.Summary.FoodId, NutritionMatchStatus.Suggested, version: [6, 0, 0, 0]), bad);
        var stale = rig.AddProduct(ids[6], Profile(good.Summary.FoodId, NutritionMatchStatus.Suggested, version: [7, 0, 0, 0]), good);
        var missing = ids[7];

        var request = new ConfirmNutritionBulkRequest(
        [
            new(ids[0], Rig.V(confirmable)), new(ids[1], Rig.V(aiNone)), new(ids[2], Rig.V(reviewedNone)), new(ids[3], Rig.V(confirmedAlready)),
            new(ids[4], Rig.V(unmatched)), new(ids[5], Rig.V(unusable)), new(ids[6], NutritionRowVersion.Encode([9, 9, 9, 9])), new(missing, null),
        ]);

        var result = await new ConfirmNutritionMatchesBulkHandler(rig.Caller, rig.Writer).HandleAsync(request, Token);

        result.Confirmed.Select(c => (c.ProductId, c.Status)).ShouldBe([(ids[0], NutritionMatchStatus.Confirmed), (ids[1], NutritionMatchStatus.NoMatch)]);
        result.NotFound.ShouldBe([missing]);
        result.Skipped.Select(s => (s.ProductId, s.Reason)).ShouldBe(
        [
            (ids[2], NutritionBulkSkipReason.AlreadyReviewed),
            (ids[3], NutritionBulkSkipReason.AlreadyReviewed),
            (ids[4], NutritionBulkSkipReason.NotSuggested),
            (ids[5], NutritionBulkSkipReason.FoodUnusable),
            (ids[6], NutritionBulkSkipReason.Conflict),
        ]);
        result.RecipesMarkedStale.ShouldBe(7);
        rig.Recipes.Marked.Single().ShouldBe([ids[0], ids[1]]);
        rig.Store.Writes.Count.ShouldBe(2);
        rig.Store.Writes.ShouldAllBe(w => w.Audit.DetailsJson!.Contains("\"bulk\":true"));
        stale.ShouldNotBeNull();
    }

    [Fact]
    public async Task Bulk_ANoProfileProduct_IsSkippedNotSuggested()
    {
        var rig = new Rig();
        rig.AddProduct(P, null);

        var result = await new ConfirmNutritionMatchesBulkHandler(rig.Caller, rig.Writer)
            .HandleAsync(new ConfirmNutritionBulkRequest([new(P, null)]), Token);

        result.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(NutritionBulkSkipReason.NotSuggested);
        result.RecipesMarkedStale.ShouldBe(0);
    }

    // ---- access ----

    private sealed class NonAdmin(bool mfa) : FridgeFork.Application.Abstractions.Auth.ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? UserId { get; } = Guid.NewGuid();

        public Guid? SessionId => null;

        public bool IsInRole(string role) => role is Roles.Premium or Roles.Pro or Roles.User || (mfa && role == Roles.Admin);

        public bool HasMultiFactor => mfa;

        public bool HasOpsKey => false;

        public string? IpAddress => null;
    }

    [Fact]
    public async Task NonAdmins_AreDenied_BeforeAnyReadOrWrite()
    {
        var rig = new Rig();
        rig.AddProduct(P, null);

        await Should.ThrowAsync<AccessDeniedException>(() =>
            new ConfirmNutritionMatchHandler(new NonAdmin(false), rig.Writer).HandleAsync(new NutritionReviewCommand(P, null), Token));
        await Should.ThrowAsync<AccessDeniedException>(() =>
            new GetNutritionReviewQueueHandler(new NonAdmin(false), rig.Store).HandleAsync(new NutritionReviewQueueQuery(null, null, null, null, null, null, null, null, null), Token));
        rig.Store.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task NoStoreRegistered_Is503Material()
    {
        await Should.ThrowAsync<NutritionReviewUnavailableException>(() =>
            new GetNutritionReviewQueueHandler(new AdminCaller()).HandleAsync(new NutritionReviewQueueQuery(null, null, null, null, null, null, null, null, null), Token));
    }

    // ---- rules ----

    [Theory]
    [InlineData(NutritionMatchStatus.Confirmed, false, false, true)]
    [InlineData(NutritionMatchStatus.NoMatch, true, false, true)]
    [InlineData(NutritionMatchStatus.NoMatch, false, false, false)]
    [InlineData(NutritionMatchStatus.Suggested, false, false, false)]
    [InlineData(NutritionMatchStatus.Suggested, false, true, true)]
    [InlineData(NutritionMatchStatus.Unmatched, false, false, false)]
    [InlineData(NutritionMatchStatus.Unmatched, true, true, true)]
    public void IsDone(NutritionMatchStatus status, bool reviewed, bool negligible, bool expected) =>
        NutritionReviewRules.IsDone(status, reviewed ? DateTime.UtcNow : null, negligible).ShouldBe(expected);

    [Theory]
    [InlineData(Unit.Piece, true)]
    [InlineData(Unit.Clove, true)]
    [InlineData(Unit.Tablespoon, true)]
    [InlineData(Unit.Pinch, true)]
    [InlineData(Unit.Gram, false)]
    [InlineData(Unit.Kilogram, false)]
    [InlineData(Unit.Unspecified, false)]
    [InlineData(Unit.ToTaste, false)]
    public void AcceptsUnitWeight_NeverMassOrNoAmount(Unit unit, bool expected) => NutritionReviewRules.AcceptsUnitWeight(unit).ShouldBe(expected);
}
