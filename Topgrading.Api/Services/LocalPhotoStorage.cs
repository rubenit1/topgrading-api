namespace Topgrading.Api.Services;

/// <summary>
/// Local filesystem implementation of <see cref="IPhotoStorage"/>.
/// Stores photos under a persistent directory on the host/App Service.
/// </summary>
public sealed class LocalPhotoStorage : IPhotoStorage
{
    private readonly string _storagePath;
    private readonly ILogger<LocalPhotoStorage> _logger;

    public LocalPhotoStorage(IConfiguration configuration, ILogger<LocalPhotoStorage> logger)
    {
        _logger = logger;
        var configuredPath = configuration.GetValue<string>("PhotoStorage:StoragePath");

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            _storagePath = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(AppContext.BaseDirectory, configuredPath);
        }
        else
        {
            _storagePath = Path.Combine(AppContext.BaseDirectory, "storage", "photos");
        }

        Directory.CreateDirectory(_storagePath);
    }

    public async Task<string> SavePhotoAsync(Stream stream, string extension, CancellationToken ct = default)
    {
        var cleanExt = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        var fileName = $"{Guid.NewGuid():N}{cleanExt}";
        var fullPath = Path.Combine(_storagePath, fileName);

        Directory.CreateDirectory(_storagePath);

        using var fileStream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        if (stream.CanSeek) stream.Position = 0;
        await stream.CopyToAsync(fileStream, ct);

        return fileName;
    }

    public Task<(Stream Stream, string ContentType)?> GetPhotoAsync(string relativePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return Task.FromResult<(Stream Stream, string ContentType)?>(null);

        // Strip directory separators to prevent path traversal attacks.
        var safeFileName = Path.GetFileName(relativePath);
        var fullPath = Path.Combine(_storagePath, safeFileName);

        if (!File.Exists(fullPath))
            return Task.FromResult<(Stream Stream, string ContentType)?>(null);

        var contentType = safeFileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : "image/jpeg";

        Stream stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        return Task.FromResult<(Stream Stream, string ContentType)?>((stream, contentType));
    }

    public Task DeletePhotoAsync(string? relativePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return Task.CompletedTask;

        try
        {
            var safeFileName = Path.GetFileName(relativePath);
            var fullPath = Path.Combine(_storagePath, safeFileName);

            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                _logger.LogInformation("Deleted photo {FileName}", safeFileName);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete photo {Path}", relativePath);
        }

        return Task.CompletedTask;
    }
}
