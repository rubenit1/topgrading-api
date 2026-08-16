using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace Topgrading.Api.Services;

public interface IImageProcessor
{
    Task<Stream> ProcessPhotoAsync(Stream inputStream, CancellationToken ct = default);
}

/// <summary>
/// Normalizes uploaded candidate photos:
/// 1. Applies EXIF orientation to the physical pixel matrix.
/// 2. Resizes to standard max 600x600 px preserving aspect ratio.
/// 3. Strips all EXIF metadata (including geolocation/GPS tags and device details).
/// 4. Re-encodes cleanly to standardized JPEG.
/// </summary>
public sealed class ImageProcessor : IImageProcessor
{
    public const int MaxDimension = 600;
    public const int JpegQuality = 85;

    public async Task<Stream> ProcessPhotoAsync(Stream inputStream, CancellationToken ct = default)
    {
        if (inputStream.CanSeek) inputStream.Position = 0;

        using var image = await Image.LoadAsync(inputStream, ct);

        // 1. Auto-orient according to EXIF before stripping metadata.
        image.Mutate(ctx => ctx.AutoOrient());

        // 2. Resize to max dimension if larger, keeping aspect ratio.
        if (image.Width > MaxDimension || image.Height > MaxDimension)
        {
            image.Mutate(ctx => ctx.Resize(new ResizeOptions
            {
                Size = new Size(MaxDimension, MaxDimension),
                Mode = ResizeMode.Max
            }));
        }

        // 3. Clear/strip all EXIF, GPS, IPTC, and XMP metadata to protect candidate privacy.
        image.Metadata.ExifProfile = null;
        image.Metadata.IptcProfile = null;
        image.Metadata.XmpProfile = null;

        // 4. Re-encode to clean standardized JPEG.
        var outputStream = new MemoryStream();
        var encoder = new JpegEncoder
        {
            Quality = JpegQuality
        };

        await image.SaveAsJpegAsync(outputStream, encoder, ct);
        outputStream.Position = 0;
        return outputStream;
    }
}
