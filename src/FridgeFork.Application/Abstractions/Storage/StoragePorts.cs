namespace FridgeFork.Application.Abstractions.Storage;

/// <summary>
/// Stores processed images under opaque keys (see <c>Users/Avatars/MediaKeys</c>). Implemented by application-api in
/// <c>Infrastructure/Storage</c>: the file system under <c>.local/storage</c> (Development, the default) or Cloudflare R2
/// (<c>Storage:Provider = R2</c>). Singleton. Never trusts a key it did not validate: callers pass keys that passed
/// <c>MediaKeys.IsValid</c>.
/// </summary>
public interface IImageStore
{
    /// <summary>Stores <paramref name="content"/> under <paramref name="key"/> (overwrites).</summary>
    Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken);

    /// <summary>Opens the image, or null when there is none. The caller disposes the stream.</summary>
    Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes the image; a missing one is not an error.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

/// <summary>An image read from the store.</summary>
/// <param name="Content">The bytes (dispose it).</param>
/// <param name="ContentType">The MIME type it was stored with.</param>
/// <param name="Length">The length in bytes, when known.</param>
public sealed record StoredImage(Stream Content, string ContentType, long? Length);

/// <summary>
/// Checks and re-encodes uploaded images (SkiaSharp, in <c>Infrastructure/Storage</c>, singleton): the file signature
/// must be JPEG, PNG or WebP, the upload at most <see cref="ImageLimits.MaxUploadBytes"/>; the result is a new image
/// (all metadata such as EXIF and GPS stripped), so nothing of the original file is ever served.
/// </summary>
public interface IImageProcessor
{
    /// <summary>Re-encodes an avatar: orientation applied, centre-cropped to a 256 px square, WebP.</summary>
    Task<ImageProcessingResult> ProcessAvatarAsync(Stream upload, CancellationToken cancellationToken);

    /// <summary>
    /// Re-encodes a recipe photo: orientation applied, scaled down so the longest edge is at most
    /// <see cref="ImageLimits.RecipePhotoMaxEdge"/> px (never up), WebP, all metadata stripped. Signature check (JPEG, PNG,
    /// WebP; else <see cref="ImageRejection.UnsupportedType"/>) and decode/pixel checks (<see cref="ImageRejection.Invalid"/>)
    /// as for avatars. The input may be up to <see cref="ImageLimits.MaxRecipePhotoBytes"/> (else
    /// <see cref="ImageRejection.TooLarge"/>).
    /// <para>
    /// Used for downloaded stock photos (backfill worker, importer) <b>and</b> for admin uploads
    /// (<c>PUT /admin/recipes/{id}/photo</c>). For an upload the handler enforces <see cref="ImageLimits.MaxUploadBytes"/>
    /// (5 MB) <b>before</b> calling this, since the 25 MB limit here is meant for stock masters, not uploads.
    /// </para>
    /// </summary>
    Task<ImageProcessingResult> ProcessRecipePhotoAsync(Stream download, CancellationToken cancellationToken);
}

/// <summary>
/// Normalises a SnapMyFridge photo in memory (SkiaSharp, <c>Infrastructure/Storage</c>, singleton; the same
/// <c>SkiaImageProcessor</c> as <see cref="IImageProcessor"/>). Nothing is written to disk, storage or logs. A separate
/// port from <see cref="IImageProcessor"/> so existing image-processor fakes need no change.
/// </summary>
public interface IScanPhotoProcessor
{
    /// <summary>
    /// Checks and re-encodes a fridge photo: at most <see cref="ImageLimits.MaxUploadBytes"/> (else
    /// <see cref="ImageRejection.TooLarge"/>), not empty (<see cref="ImageRejection.Empty"/>), a JPEG, PNG or WebP signature
    /// (<see cref="ImageRejection.UnsupportedType"/>), at most <see cref="ImageLimits.MaxPixels"/> before decoding and a
    /// successful decode (<see cref="ImageRejection.Invalid"/>). Then: EXIF orientation applied, scaled down so the longest
    /// edge is at most <paramref name="maxEdge"/> px (never up), re-encoded as JPEG quality 80 from pixels only, so no
    /// metadata (EXIF, GPS, ICC, XMP) survives.
    /// </summary>
    /// <param name="upload">The uploaded file (read once, up to the cap).</param>
    /// <param name="maxEdge">The longest edge of the output in px (<c>SnapFridge:MaxImageEdge</c>, 256–4096).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ScanPhotoResult> ProcessScanPhotoAsync(Stream upload, int maxEdge, CancellationToken cancellationToken);
}

/// <summary>The outcome of <see cref="IScanPhotoProcessor.ProcessScanPhotoAsync"/>: a JPEG, or why it was refused.</summary>
/// <param name="Jpeg">The re-encoded JPEG, when accepted.</param>
/// <param name="Width">Its width in px (0 when refused).</param>
/// <param name="Height">Its height in px (0 when refused).</param>
/// <param name="Rejection">Why it was refused, or null.</param>
public sealed record ScanPhotoResult(byte[]? Jpeg, int Width, int Height, ImageRejection? Rejection)
{
    /// <summary>The MIME type of <see cref="Jpeg"/>.</summary>
    public const string ContentType = "image/jpeg";

    public static ScanPhotoResult Accepted(byte[] jpeg, int width, int height) => new(jpeg, width, height, null);

    public static ScanPhotoResult Rejected(ImageRejection rejection) => new(null, 0, 0, rejection);
}

/// <summary>Upload limits.</summary>
public static class ImageLimits
{
    /// <summary>The largest accepted upload: 5 MB.</summary>
    public const long MaxUploadBytes = 5 * 1024 * 1024;

    /// <summary>Avatars are stored as squares of this size (px).</summary>
    public const int AvatarSize = 256;

    /// <summary>Recipe photos are scaled down to at most this many px on the longest edge.</summary>
    public const int RecipePhotoMaxEdge = 1200;

    /// <summary>The largest source file a recipe photo may be processed from: 25 MB (stock masters, not user uploads).</summary>
    public const long MaxRecipePhotoBytes = 25 * 1024 * 1024;

    /// <summary>Images with more pixels than this are refused before decoding (decompression bombs): 50 megapixels.</summary>
    public const long MaxPixels = 50_000_000;
}

/// <summary>Why an upload was refused.</summary>
public enum ImageRejection
{
    /// <summary>Over <see cref="ImageLimits.MaxUploadBytes"/> (413).</summary>
    TooLarge = 0,

    /// <summary>Not a JPEG, PNG or WebP by its signature (415).</summary>
    UnsupportedType = 1,

    /// <summary>The signature matched but the image could not be decoded, or it is too large in pixels (415).</summary>
    Invalid = 2,

    /// <summary>The upload is empty (400).</summary>
    Empty = 3,
}

/// <summary>The outcome of processing: the new image, or why it was refused.</summary>
/// <param name="Content">The re-encoded image, when accepted.</param>
/// <param name="ContentType">Its MIME type (<c>image/webp</c>).</param>
/// <param name="Extension">Its file extension without the dot (<c>webp</c>).</param>
/// <param name="Rejection">Why it was refused, or null.</param>
public sealed record ImageProcessingResult(byte[]? Content, string? ContentType, string? Extension, ImageRejection? Rejection)
{
    public static ImageProcessingResult Accepted(byte[] content, string contentType, string extension) => new(content, contentType, extension, null);

    public static ImageProcessingResult Rejected(ImageRejection rejection) => new(null, null, null, rejection);
}
