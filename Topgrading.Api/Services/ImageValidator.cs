namespace Topgrading.Api.Services;

/// <summary>
/// Validates candidate profile photo uploads against real magic byte signatures and size constraints.
/// Never relies on client-supplied MIME types or file extensions.
/// </summary>
public static class ImageValidator
{
    private static readonly byte[] JpegHeader = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PngHeader  = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public const long MaxSizeBytes = 10 * 1024 * 1024; // 10 MB maximum upload size

    public static (bool IsValid, string ContentType, string Extension) ValidateImage(Stream stream)
    {
        if (stream == null || stream.Length == 0 || stream.Length > MaxSizeBytes)
            return (false, string.Empty, string.Empty);

        byte[] header = new byte[8];
        long originalPosition = stream.CanSeek ? stream.Position : 0;

        int bytesRead = stream.Read(header, 0, header.Length);
        if (stream.CanSeek)
            stream.Position = originalPosition;

        if (bytesRead < 8)
            return (false, string.Empty, string.Empty);

        // JPEG check (FF D8 FF)
        if (header[0] == JpegHeader[0] && header[1] == JpegHeader[1] && header[2] == JpegHeader[2])
            return (true, "image/jpeg", ".jpg");

        // PNG check (89 50 4E 47 0D 0A 1A 0A)
        if (header.SequenceEqual(PngHeader))
            return (true, "image/png", ".png");

        return (false, string.Empty, string.Empty);
    }
}
