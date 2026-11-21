using Microsoft.Extensions.Configuration;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Audit;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Tests.Saved;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Account;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.MyFridge;

/// <summary>The extra-fridge feature: plan limits and capabilities, validators, the problem each store outcome maps to, the export file name.</summary>
public sealed class FridgeManagementTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- limits and capabilities

    [Theory]
    [InlineData(RoleLevel.None, false, 0)]
    [InlineData(RoleLevel.User, false, 0)]
    [InlineData(RoleLevel.Pro, true, 1)]
    [InlineData(RoleLevel.Premium, true, 3)]
    [InlineData(RoleLevel.Admin, true, null)]
    [InlineData(RoleLevel.SuperAdmin, true, null)]
    public void Capabilities_PerLevel_ReportTheExtraFridgeLimit(RoleLevel level, bool canSave, int? limit)
    {
        var caps = Capabilities.For(level);

        caps.CanSaveFridges.ShouldBe(canSave);
        caps.ExtraFridgeLimit.ShouldBe(limit);
    }

    [Fact]
    public void NegativeConfiguredLimit_IsReadAsZero_AndNoFridgesAreAllowed()
    {
        var limits = new PlanLimitsOptions { Pro = new PlanTierLimits { ExtraFridges = -4 } };

        limits.For(RoleLevel.Pro).ExtraFridges.ShouldBe(0);
        Capabilities.For(RoleLevel.Pro, limits).CanSaveFridges.ShouldBeFalse();
    }

    [Fact]
    public void ConfigurationBinding_ReadsExtraFridges()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Limits:Pro:ExtraFridges"] = "2", ["Limits:Premium:ExtraFridges"] = "7" })
            .Build();

        PlanLimitsOptions limits;
        limits = config.GetSection(PlanLimitsOptions.SectionName).Get<PlanLimitsOptions>()!;

        limits.Pro.ExtraFridges.ShouldBe(2);
        limits.Premium.ExtraFridges.ShouldBe(7);
        limits.Free.ExtraFridges.ShouldBe(0);
    }

    [Fact]
    public void WireName_OfTheFridgeKind_IsFridge() =>
        SavedLimitReachedException.WireName(SavedItemKind.Fridge).ShouldBe("fridge");

    // ---------------------------------------------------------------- validators

    public static TheoryData<string, bool> Names => new()
    {
        { "Cottage", true },
        { "  Cottage  ", true },
        { new string('a', 40), true },
        { new string('a', 41), false },
        { "", false },
        { "   ", false },
        { "two\nlines", false },
        { "bidi‮evil", false },
        { "nul\u0000", false },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void CreateValidator_AcceptsOnlyOneLineNamesOfOneToFortyCharacters(string name, bool valid) =>
        new CreateFridgeRequestValidator().Validate(new CreateFridgeRequest(name)).IsValid.ShouldBe(valid);

    [Theory]
    [MemberData(nameof(Names))]
    public void RenameValidator_AppliesTheSameNameRules(string name, bool valid) =>
        new RenameFridgeCommandValidator().Validate(new RenameFridgeCommand(Guid.NewGuid(), new RenameFridgeRequest(name))).IsValid.ShouldBe(valid);

    [Fact]
    public void IdValidators_RefuseAnEmptyGuid()
    {
        new RenameFridgeCommandValidator().Validate(new RenameFridgeCommand(Guid.Empty, new RenameFridgeRequest("A"))).IsValid.ShouldBeFalse();
        new FridgeIdCommandValidator().Validate(new FridgeIdCommand(Guid.Empty)).IsValid.ShouldBeFalse();
        new SetActiveFridgeRequestValidator().Validate(new SetActiveFridgeRequest(Guid.Empty)).IsValid.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- outcome mapping through the handlers

    private sealed class OutcomeStore(FridgeWriteOutcome outcome) : IFridgeStore
    {
        public int? LastLimit { get; private set; }

        public string? LastName { get; private set; }

        public Task<FridgeOverview> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new FridgeOverview([new FridgeRecord(Guid.NewGuid(), null, true, true, 0, Now.UtcDateTime)], 2));

        public Task<FridgeWriteOutcome> CreateCopyAsync(Guid userId, Guid newId, string name, int? limit, CancellationToken cancellationToken)
        {
            LastLimit = limit;
            LastName = name;
            return Task.FromResult(outcome);
        }

        public Task<FridgeWriteOutcome> RenameAsync(Guid userId, Guid fridgeId, string name, CancellationToken cancellationToken) => Task.FromResult(outcome);

        public Task<FridgeWriteOutcome> DeleteAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken) => Task.FromResult(outcome);

        public Task<FridgeWriteOutcome> ActivateAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken) => Task.FromResult(outcome);
    }

    private static T Make<T>(Func<IFridgeStore, SavedItemsPlanSync, PlanLimitsOptions, T> build, FridgeWriteOutcome outcome, RoleLevel level, out OutcomeStore store)
    {
        var caller = TestCaller.At(level);
        store = new OutcomeStore(outcome);
        return build(store, new SavedItemsPlanSync(new FakeSavedItemsStore(), caller, new FixedUtcClock(Now)), new PlanLimitsOptions());
    }

    [Fact]
    public async Task Delete_OnTheMainFridge_Is409MainFridge()
    {
        var handler = Make((s, p, l) => new DeleteFridgeHandler(s, p, l), FridgeWriteOutcome.MainFridge, RoleLevel.Pro, out _);

        var ex = await Should.ThrowAsync<StateConflictException>(() => handler.HandleAsync(new FridgeIdCommand(Guid.NewGuid()), Token));

        ex.Code.ShouldBe(FridgeProblemCodes.MainFridge);
    }

    [Fact]
    public async Task Rename_ToATakenName_Is409NameTaken()
    {
        var handler = Make((s, p, l) => new RenameFridgeHandler(s, p, l), FridgeWriteOutcome.NameTaken, RoleLevel.Pro, out _);

        var ex = await Should.ThrowAsync<StateConflictException>(() =>
            handler.HandleAsync(new RenameFridgeCommand(Guid.NewGuid(), new RenameFridgeRequest("Cottage")), Token));

        ex.Code.ShouldBe(FridgeProblemCodes.FridgeNameTaken);
    }

    [Fact]
    public async Task Activate_OfAnUnknownFridge_Is404()
    {
        var handler = Make((s, p, l) => new SetActiveFridgeHandler(s, p, l), FridgeWriteOutcome.NotFound, RoleLevel.User, out _);

        await Should.ThrowAsync<EntityNotFoundException>(() => handler.HandleAsync(new SetActiveFridgeRequest(Guid.NewGuid()), Token));
    }

    [Fact]
    public async Task Create_AtTheLimit_IsSavedLimitReached_OfKindFridge_WithTheTrimmedNameAndPlanLimitPassedToTheStore()
    {
        var handler = Make((s, p, l) => new CreateFridgeHandler(s, p, l), FridgeWriteOutcome.LimitReached, RoleLevel.Pro, out var store);

        var ex = await Should.ThrowAsync<SavedLimitReachedException>(() => handler.HandleAsync(new CreateFridgeRequest("  Cottage "), Token));

        ex.Kind.ShouldBe(SavedItemKind.Fridge);
        ex.Limit.ShouldBe(1);
        store.LastName.ShouldBe("Cottage");
        store.LastLimit.ShouldBe(1);
    }

    [Fact]
    public async Task Create_OnAFreeAccount_Is403_AndNeverReachesTheStore()
    {
        var handler = Make((s, p, l) => new CreateFridgeHandler(s, p, l), FridgeWriteOutcome.Done, RoleLevel.User, out var store);

        await Should.ThrowAsync<ActionForbiddenException>(() => handler.HandleAsync(new CreateFridgeRequest("Cottage"), Token));

        store.LastName.ShouldBeNull();
    }

    [Fact]
    public async Task List_ReportsTheLimitOfThePlan_AndTheHiddenCount()
    {
        var handler = Make((s, p, l) => new ListFridgesHandler(s, p, l), FridgeWriteOutcome.Done, RoleLevel.Premium, out _);

        var response = await handler.HandleAsync(Token);

        response.ExtraFridgeLimit.ShouldBe(3);
        response.HiddenCount.ShouldBe(2);
        response.ExtraFridgeCount.ShouldBe(0);
    }

    // ---------------------------------------------------------------- export file name

    [Fact]
    public void ExportFileName_UsesTheUtcDate()
    {
        var document = new UserDataExportDocument(1, new DateTimeOffset(2026, 11, 18, 23, 30, 0, TimeSpan.FromHours(-3)), Language.En, null!);

        document.FileName().ShouldBe("fridgefork-data-2026-11-19.json");
    }

    // ---------------------------------------------------------------- audit validator

    private static AdminAuditListRequest Audit(
        string? action = null, int? page = null, int? pageSize = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? email = null) =>
        new(null, email, action, null, null, from, to, page, pageSize);

    [Theory]
    [InlineData("auth", true)]
    [InlineData("auth.login", true)]
    [InlineData("account.data-exported", true)]
    [InlineData("Auth", false)]
    [InlineData("auth login", false)]
    [InlineData("auth*", false)]
    [InlineData(".auth", false)]
    public void AuditValidator_Action(string action, bool valid) =>
        new AdminAuditListRequestValidator().Validate(Audit(action: action)).IsValid.ShouldBe(valid);

    [Theory]
    [InlineData(0, null, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 100, true)]
    [InlineData(1, 101, false)]
    [InlineData(1, 0, false)]
    [InlineData(100_001, null, false)]
    public void AuditValidator_Paging(int page, int? pageSize, bool valid) =>
        new AdminAuditListRequestValidator().Validate(Audit(page: page, pageSize: pageSize)).IsValid.ShouldBe(valid);

    [Fact]
    public void AuditValidator_FromMustBeBeforeTo()
    {
        var validator = new AdminAuditListRequestValidator();

        validator.Validate(Audit(from: Now, to: Now.AddDays(1))).IsValid.ShouldBeTrue();
        validator.Validate(Audit(from: Now, to: Now)).IsValid.ShouldBeFalse();
        validator.Validate(Audit(from: Now, to: Now.AddDays(-1))).IsValid.ShouldBeFalse();
        validator.Validate(Audit(to: Now)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void AuditValidator_RefusesALongOrMultilineEmail()
    {
        var validator = new AdminAuditListRequestValidator();

        validator.Validate(Audit(email: new string('a', 257))).IsValid.ShouldBeFalse();
        validator.Validate(Audit(email: "a\nb")).IsValid.ShouldBeFalse();
    }
}
