using FridgeFork.Application.Users;
using FridgeFork.Infrastructure.Storage;

namespace FridgeFork.Application.Tests.Storage;

/// <summary>The development image store: one file per valid key under its root, and no key can walk out of the root.</summary>
public sealed class FileSystemImageStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APutImage_CanBeOpened_WithItsBytesAndContentType()
    {
        var store = new FileSystemImageStore(_root);
        var key = MediaKeys.NewAvatarKey("webp");

        await store.PutAsync(key, new byte[] { 1, 2, 3, 4 }, "image/webp", Token);
        await using var image = (await store.OpenAsync(key, Token)).ShouldNotBeNull().Content;
        using var copy = new MemoryStream();
        await image.CopyToAsync(copy, Token);

        copy.ToArray().ShouldBe([1, 2, 3, 4]);
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length.ShouldBe(1, "no temporary file is left behind");
    }

    [Fact]
    public async Task AMissingImage_OpensAsNull_AndDeletingItIsNotAnError()
    {
        var store = new FileSystemImageStore(_root);
        var key = MediaKeys.NewAvatarKey("webp");

        (await store.OpenAsync(key, Token)).ShouldBeNull();
        await store.DeleteAsync(key, Token);
    }

    [Fact]
    public async Task ADeletedImage_IsGone()
    {
        var store = new FileSystemImageStore(_root);
        var key = MediaKeys.NewAvatarKey("webp");
        await store.PutAsync(key, new byte[] { 9 }, "image/webp", Token);

        await store.DeleteAsync(key, Token);

        (await store.OpenAsync(key, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task PuttingTheSameKeyAgain_Overwrites()
    {
        var store = new FileSystemImageStore(_root);
        var key = MediaKeys.NewAvatarKey("webp");
        await store.PutAsync(key, new byte[] { 1 }, "image/webp", Token);
        await store.PutAsync(key, new byte[] { 2, 2 }, "image/webp", Token);

        await using var image = (await store.OpenAsync(key, Token)).ShouldNotBeNull().Content;

        image.Length.ShouldBe(2);
    }

    [Theory]
    [InlineData("../outside.webp")]
    [InlineData("avatars/../../outside.webp")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("avatars\\0123456789abcdef0123456789abcdef.webp")]
    [InlineData("avatars/0123456789abcdef0123456789abcdef.png")]
    [InlineData("")]
    public async Task AKeyThatIsNotAValidMediaKey_IsRefused_ForEveryOperation(string key)
    {
        var store = new FileSystemImageStore(_root);

        await Should.ThrowAsync<ArgumentException>(() => store.PutAsync(key, new byte[] { 1 }, "image/webp", Token));
        await Should.ThrowAsync<ArgumentException>(() => store.OpenAsync(key, Token));
        await Should.ThrowAsync<ArgumentException>(() => store.DeleteAsync(key, Token));
        Directory.Exists(_root).ShouldBeFalse("a refused key creates nothing");
    }
}
