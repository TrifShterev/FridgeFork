using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>
/// The admin recipe photo use cases (upload and remove), their validator and the <c>imageSource</c> mapping, with a fake
/// store, editor, image processor and image store: no database, no files.
/// </summary>
public sealed class AdminRecipePhotoTests
{
    private static readonly Guid RecipeId = Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000a1");
    private const string OldKey = "recipes/0123456789abcdef0123456789abcdef.webp";

    // ---------------------------------------------------------------- fakes

    private sealed class Caller(bool admin = true, bool mfa = true, bool signedIn = true) : ICurrentUser
    {
        public bool IsAuthenticated => signedIn;

        public Guid? UserId { get; } = signedIn ? Guid.Parse("cccccccc-0000-0000-0000-000000000001") : null;

        public Guid? SessionId => null;

        public bool IsInRole(string role) => admin ? role is Roles.Admin or Roles.Pro or Roles.User : role is Roles.User;

        public bool HasMultiFactor => mfa;

        public bool HasOpsKey => false;

        public string? IpAddress => null;
    }

    private sealed class FakeStore(AdminRecipeRecord? record) : IAdminRecipeStore
    {
        public AdminRecipeRecord? Record { get; set; } = record;

        public Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken) =>
            Task.FromResult(Record is not null && Record.Id == recipeId ? Record : null);

        public Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken) => Task.FromResult<byte[]>([1]);

        public Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeEditor : IAdminRecipeEditor
    {
        public List<AdminRecipePhotoSet> Sets { get; } = [];

        public List<AdminRecipeStateChange> Clears { get; } = [];

        public string? PreviousToReturn { get; set; }

        public string RemovedToReturn { get; set; } = OldKey;

        public Exception? Throw { get; set; }

        public Action? OnCleared { get; set; }

        public Task<IReadOnlySet<Guid>> FindExistingProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(productIds.ToHashSet());

        public Task<Guid> CreateAsync(AdminRecipeCreate command, CancellationToken cancellationToken) => Task.FromResult(Guid.NewGuid());

        public Task UpdateAsync(AdminRecipeUpdate command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RestoreAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> SetPhotoAsync(AdminRecipePhotoSet command, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Sets.Add(command);
            return Task.FromResult(PreviousToReturn);
        }

        public Task<string> ClearPhotoAsync(AdminRecipeStateChange command, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Clears.Add(command);
            OnCleared?.Invoke();
            return Task.FromResult(RemovedToReturn);
        }
    }

    private sealed class FakeProcessor : IImageProcessor
    {
        public int Calls { get; private set; }

        public ImageProcessingResult Result { get; set; } = ImageProcessingResult.Accepted([1, 2, 3], "image/webp", "webp");

        public Task<ImageProcessingResult> ProcessAvatarAsync(Stream upload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ImageProcessingResult> ProcessRecipePhotoAsync(Stream download, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeImages : IImageStore
    {
        public List<string> Puts { get; } = [];

        public List<string> Deleted { get; } = [];

        public Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
        {
            Puts.Add(key);
            return Task.CompletedTask;
        }

        public Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken) => Task.FromResult<StoredImage?>(null);

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            Deleted.Add(key);
            return Task.CompletedTask;
        }
    }

    private sealed class Setup
    {
        public Setup(AdminRecipeRecord? record, Caller? caller = null)
        {
            Store = new FakeStore(record);
            Upload = new UploadAdminRecipePhotoHandler(
                Processor, Images, Editor, Store, Index, caller ?? new Caller(), NullLogger<UploadAdminRecipePhotoHandler>.Instance);
            Remove = new RemoveAdminRecipePhotoHandler(
                Images, Editor, Store, Index, caller ?? new Caller(), NullLogger<RemoveAdminRecipePhotoHandler>.Instance);
        }

        public FakeStore Store { get; }

        public FakeEditor Editor { get; } = new();

        public FakeProcessor Processor { get; } = new();

        public FakeImages Images { get; } = new();

        // A null refresher throws inside the updater, which is caught and logged: the index refresh never fails a request.
        public CatalogueIndexUpdater Index { get; } = new(null!, NullLogger<CatalogueIndexUpdater>.Instance);

        public UploadAdminRecipePhotoHandler Upload { get; }

        public RemoveAdminRecipePhotoHandler Remove { get; }

        public string Etag => RecipeVersionTag.Format(RecipeVersion.Of(Store.Record!));

        public UploadAdminRecipePhotoCommand Command(
            string? ifMatch,
            long length = 3,
            string? credit = null,
            string? creditUrl = null) =>
            new(RecipeId, ifMatch, new MemoryStream([1, 2, 3]), length, credit, creditUrl);
    }

    private static AdminRecipeRecord Record(
        string? imageKey = null,
        RecipeImageSearchStatus status = RecipeImageSearchStatus.NotSearched,
        DateTime? deletedAt = null) =>
        new(
            RecipeId,
            "a-recipe",
            null,
            null,
            ClassificationStatus.Unclassified,
            null,
            null,
            30,
            2,
            [new AdminRecipeTranslation(Language.Bg, "Title", null, TranslationStatus.Source, null, null, null, [10])],
            [],
            [])
        {
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            RowVersion = [1, 2, 3, 4, 5, 6, 7, 8],
            ImageKey = imageKey,
            ImageSearchStatus = status,
            DeletedAt = deletedAt,
        };

    // ---------------------------------------------------------------- upload

    [Fact]
    public async Task Upload_Succeeds_StoresTheFile_SetsThePhotoWithTheCredit_AndDeletesThePreviousFile()
    {
        var setup = new Setup(Record(OldKey, RecipeImageSearchStatus.Matched));
        setup.Editor.PreviousToReturn = OldKey;

        var response = await setup.Upload.HandleAsync(
            setup.Command(setup.Etag, credit: "  Ana   Petrova ", creditUrl: " https://example.test/ana "), TestContext.Current.CancellationToken);

        var set = setup.Editor.Sets.ShouldHaveSingleItem();
        set.RecipeId.ShouldBe(RecipeId);
        set.Attribution.ShouldBe("Ana Petrova");
        set.SourceUrl.ShouldBe("https://example.test/ana");
        MediaKeys.IsValid(set.ImageKey).ShouldBeTrue();
        setup.Images.Puts.ShouldBe([set.ImageKey]);
        setup.Images.Deleted.ShouldBe([OldKey]);
        setup.Processor.Calls.ShouldBe(1);
        response.Id.ShouldBe(RecipeId);
    }

    [Fact]
    public async Task Upload_Response_ReflectsTheStoredRecord_ImageSourceUploaded()
    {
        var setup = new Setup(Record());
        var etag = setup.Etag;
        // Simulate the editor's commit: the next read returns the uploaded state.
        setup.Store.Record = Record("recipes/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.webp", RecipeImageSearchStatus.Uploaded);

        var response = await setup.Upload.HandleAsync(setup.Command(etag), TestContext.Current.CancellationToken);

        response.ImageSource.ShouldBe(AdminRecipeImageSource.Uploaded);
        response.HasImage.ShouldBeTrue();
    }

    [Fact]
    public async Task Upload_WithoutACredit_DropsTheCreditUrl()
    {
        var setup = new Setup(Record());

        await setup.Upload.HandleAsync(
            setup.Command(setup.Etag, credit: "   ", creditUrl: "https://example.test/x"), TestContext.Current.CancellationToken);

        var set = setup.Editor.Sets.ShouldHaveSingleItem();
        set.Attribution.ShouldBeNull();
        set.SourceUrl.ShouldBeNull();
    }

    [Fact]
    public async Task Upload_OverFiveMegabytes_IsTooLarge_AndTheProcessorNeverRuns()
    {
        var setup = new Setup(Record());

        var ex = await Should.ThrowAsync<ImageRejectedException>(() =>
            setup.Upload.HandleAsync(setup.Command(setup.Etag, length: ImageLimits.MaxUploadBytes + 1), TestContext.Current.CancellationToken));

        ex.Rejection.ShouldBe(ImageRejection.TooLarge);
        setup.Processor.Calls.ShouldBe(0);
        setup.Images.Puts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ImageRejection.UnsupportedType)]
    [InlineData(ImageRejection.Invalid)]
    public async Task Upload_RejectedByTheProcessor_StoresNothing(ImageRejection rejection)
    {
        var setup = new Setup(Record());
        setup.Processor.Result = ImageProcessingResult.Rejected(rejection);

        var ex = await Should.ThrowAsync<ImageRejectedException>(() =>
            setup.Upload.HandleAsync(setup.Command(setup.Etag), TestContext.Current.CancellationToken));

        ex.Rejection.ShouldBe(rejection);
        setup.Images.Puts.ShouldBeEmpty();
        setup.Editor.Sets.ShouldBeEmpty();
    }

    [Fact]
    public async Task Upload_WhenTheEditorThrows_DeletesTheNewFile_AndRethrows()
    {
        var setup = new Setup(Record(OldKey, RecipeImageSearchStatus.Matched));
        setup.Editor.Throw = new ConcurrencyConflictException();

        await Should.ThrowAsync<ConcurrencyConflictException>(() =>
            setup.Upload.HandleAsync(setup.Command(setup.Etag), TestContext.Current.CancellationToken));

        setup.Images.Puts.ShouldHaveSingleItem();
        setup.Images.Deleted.ShouldBe(setup.Images.Puts, "the new file is removed again, the old one stays");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-valid-key")]
    [InlineData("../etc/passwd")]
    public async Task Upload_WithoutAUsablePreviousKey_DeletesNothing(string? previous)
    {
        var setup = new Setup(Record());
        setup.Editor.PreviousToReturn = previous;

        await setup.Upload.HandleAsync(setup.Command(setup.Etag), TestContext.Current.CancellationToken);

        setup.Images.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task Upload_ForAnUnknownRecipe_Fails_BeforeTheProcessorRuns()
    {
        var setup = new Setup(null);

        await Should.ThrowAsync<EntityNotFoundException>(() =>
            setup.Upload.HandleAsync(setup.Command(RecipeVersionTag.Format(RecipeVersion.Of(Record()))), TestContext.Current.CancellationToken));

        setup.Processor.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Upload_ForADeletedRecipe_IsAConflict_BeforeTheProcessorRuns()
    {
        var setup = new Setup(Record(deletedAt: DateTime.UtcNow));

        var ex = await Should.ThrowAsync<StateConflictException>(() =>
            setup.Upload.HandleAsync(setup.Command(setup.Etag), TestContext.Current.CancellationToken));

        ex.Code.ShouldBe("recipe-deleted");
        setup.Processor.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Upload_WithAStaleIfMatch_IsAConcurrencyConflict_BeforeTheProcessorRuns()
    {
        var setup = new Setup(Record());
        var stale = RecipeVersionTag.Format(new RecipeVersion([9, 9, 9, 9, 9, 9, 9, 9], new Dictionary<Language, byte[]> { [Language.Bg] = [10] }));

        await Should.ThrowAsync<ConcurrencyConflictException>(() =>
            setup.Upload.HandleAsync(setup.Command(stale), TestContext.Current.CancellationToken));

        setup.Processor.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Upload_WithoutIfMatch_IsPreconditionRequired()
    {
        var setup = new Setup(Record());

        await Should.ThrowAsync<PreconditionRequiredException>(() =>
            setup.Upload.HandleAsync(setup.Command(null), TestContext.Current.CancellationToken));
        await Should.ThrowAsync<PreconditionRequiredException>(() =>
            setup.Upload.HandleAsync(setup.Command("*"), TestContext.Current.CancellationToken));

        setup.Processor.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Upload_WithAMalformedIfMatch_IsAConcurrencyConflict()
    {
        var setup = new Setup(Record());

        await Should.ThrowAsync<ConcurrencyConflictException>(() =>
            setup.Upload.HandleAsync(setup.Command("\"garbage\""), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task Upload_ByANonAdmin_IsAccessDenied(bool admin, bool mfa, bool signedIn)
    {
        var setup = new Setup(Record(), new Caller(admin, mfa, signedIn));

        var ex = await Should.ThrowAsync<AccessDeniedException>(() =>
            setup.Upload.HandleAsync(setup.Command(setup.Etag), TestContext.Current.CancellationToken));

        ex.IsAuthenticated.ShouldBe(signedIn);
        setup.Processor.Calls.ShouldBe(0);
        setup.Images.Puts.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- remove

    [Fact]
    public async Task Remove_ClearsThePhoto_AndDeletesTheFile()
    {
        var setup = new Setup(Record(OldKey, RecipeImageSearchStatus.Uploaded));
        setup.Editor.RemovedToReturn = OldKey;
        var etag = setup.Etag;
        setup.Editor.OnCleared = () => setup.Store.Record = Record();

        var response = await setup.Remove.HandleAsync(new AdminRecipeStateCommand(RecipeId, etag), TestContext.Current.CancellationToken);

        setup.Editor.Clears.ShouldHaveSingleItem().RecipeId.ShouldBe(RecipeId);
        setup.Images.Deleted.ShouldBe([OldKey]);
        response.ImageSource.ShouldBe(AdminRecipeImageSource.None);
        response.HasImage.ShouldBeFalse();
    }

    [Fact]
    public async Task Remove_WithoutAPhoto_IsAConflict()
    {
        var setup = new Setup(Record());

        var ex = await Should.ThrowAsync<StateConflictException>(() =>
            setup.Remove.HandleAsync(new AdminRecipeStateCommand(RecipeId, setup.Etag), TestContext.Current.CancellationToken));

        ex.Code.ShouldBe("recipe-has-no-photo");
        setup.Editor.Clears.ShouldBeEmpty();
    }

    [Fact]
    public async Task Remove_ForADeletedRecipe_IsAConflict()
    {
        var setup = new Setup(Record(OldKey, deletedAt: DateTime.UtcNow));

        var ex = await Should.ThrowAsync<StateConflictException>(() =>
            setup.Remove.HandleAsync(new AdminRecipeStateCommand(RecipeId, setup.Etag), TestContext.Current.CancellationToken));

        ex.Code.ShouldBe("recipe-deleted");
    }

    [Fact]
    public async Task Remove_WithAStaleIfMatch_IsAConcurrencyConflict()
    {
        var setup = new Setup(Record(OldKey));
        var stale = RecipeVersionTag.Format(new RecipeVersion([9, 9, 9, 9, 9, 9, 9, 9], new Dictionary<Language, byte[]> { [Language.Bg] = [10] }));

        await Should.ThrowAsync<ConcurrencyConflictException>(() =>
            setup.Remove.HandleAsync(new AdminRecipeStateCommand(RecipeId, stale), TestContext.Current.CancellationToken));

        setup.Editor.Clears.ShouldBeEmpty();
        setup.Images.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task Remove_WithoutIfMatch_IsPreconditionRequired()
    {
        var setup = new Setup(Record(OldKey));

        await Should.ThrowAsync<PreconditionRequiredException>(() =>
            setup.Remove.HandleAsync(new AdminRecipeStateCommand(RecipeId, null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Remove_ByANonAdmin_IsAccessDenied()
    {
        var setup = new Setup(Record(OldKey), new Caller(admin: false));

        await Should.ThrowAsync<AccessDeniedException>(() =>
            setup.Remove.HandleAsync(new AdminRecipeStateCommand(RecipeId, setup.Etag), TestContext.Current.CancellationToken));

        setup.Editor.Clears.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the source mapping

    [Theory]
    [InlineData(null, RecipeImageSearchStatus.NotSearched, AdminRecipeImageSource.None)]
    [InlineData(null, RecipeImageSearchStatus.Uploaded, AdminRecipeImageSource.None)]
    [InlineData("", RecipeImageSearchStatus.Matched, AdminRecipeImageSource.None)]
    [InlineData(OldKey, RecipeImageSearchStatus.Matched, AdminRecipeImageSource.Stock)]
    [InlineData(OldKey, RecipeImageSearchStatus.NotSearched, AdminRecipeImageSource.Stock)]
    [InlineData(OldKey, RecipeImageSearchStatus.Uploaded, AdminRecipeImageSource.Uploaded)]
    public void ImageSourceOf_MapsTheKeyAndTheStatus(string? key, RecipeImageSearchStatus status, AdminRecipeImageSource expected) =>
        AdminRecipeResponse.ImageSourceOf(Record(key, status)).ShouldBe(expected);

    // ---------------------------------------------------------------- the validator

    private static readonly UploadAdminRecipePhotoCommandValidator Validator = new();

    private static string[] Failures(string? credit, string? creditUrl, long length = 10)
    {
        var result = Validator.Validate(new UploadAdminRecipePhotoCommand(RecipeId, "\"x\"", new MemoryStream([1]), length, credit, creditUrl));
        return [.. result.Errors.Select(e => e.PropertyName).Distinct()];
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("Ana", null)]
    [InlineData("Ана Петрова", "https://example.test/ana")]
    [InlineData("Ana", "")]
    [InlineData("Ana", "  ")]
    public void Validator_AcceptsAValidCredit(string? credit, string? url) => Failures(credit, url).ShouldBeEmpty();

    [Fact]
    public void Validator_CreditLength_IsCheckedAfterTrimming()
    {
        Failures(new string('a', 50), null).ShouldBeEmpty();
        Failures("  " + new string('a', 50) + "  ", null).ShouldBeEmpty();
        Failures(new string('a', 51), null).ShouldBe(["credit"]);
    }

    [Theory]
    [InlineData("Ana\nPetrova")]
    [InlineData("Ana\u0007")]
    [InlineData("Ana‮Petrova")]
    [InlineData("Ana‎Petrova")]
    [InlineData("Ana⁦Petrova")]
    public void Validator_RejectsControlAndBidiCharactersInTheCredit(string credit) =>
        Failures(credit, null).ShouldBe(["credit"]);

    [Theory]
    [InlineData("http://example.test/a")]
    [InlineData("ftp://example.test/a")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/relative/path")]
    [InlineData("example.test/a")]
    [InlineData("https://user:pw@example.test/a")]
    [InlineData("https://user@example.test/a")]
    [InlineData("not a url")]
    public void Validator_RejectsACreditUrlThatIsNotAbsoluteHttps(string url) =>
        Failures("Ana", url).ShouldBe(["creditUrl"]);

    [Fact]
    public void Validator_CreditUrlLength_IsCappedAt400()
    {
        var ok = "https://example.test/" + new string('a', 400 - "https://example.test/".Length);
        Failures("Ana", ok).ShouldBeEmpty();
        Failures("Ana", ok + "a").ShouldBe(["creditUrl"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Validator_CreditUrlWithoutACredit_IsRejected(string? credit) =>
        Failures(credit, "https://example.test/a").ShouldBe(["creditUrl"]);

    [Fact]
    public void Validator_RequiresANonEmptyFile() => Failures(null, null, length: 0).ShouldBe(["file"]);
}
