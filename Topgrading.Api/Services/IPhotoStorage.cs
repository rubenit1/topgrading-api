namespace Topgrading.Api.Services;

/// <summary>
/// Abstraction for storing and retrieving candidate portrait photos.
/// Keeps physical file/blob storage decoupled from business and controller logic.
/// </summary>
public interface IPhotoStorage
{
    /// <summary>Saves an image stream to persistent storage and returns the relative path.</summary>
    Task<string> SavePhotoAsync(Stream stream, string extension, CancellationToken ct = default);

    /// <summary>Retrieves a photo stream and its MIME content type, or null if not found.</summary>
    Task<(Stream Stream, string ContentType)?> GetPhotoAsync(string relativePath, CancellationToken ct = default);

    /// <summary>Deletes a photo file from persistent storage if it exists.</summary>
    Task DeletePhotoAsync(string? relativePath, CancellationToken ct = default);
}
