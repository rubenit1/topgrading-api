using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Topgrading.Api.Services;

public interface IPhotoTokenService
{
    string GenerateCandidatePhotoToken(int candidateId, TimeSpan? lifetime = null);
    bool ValidateCandidatePhotoToken(int candidateId, string? token);

    string GenerateFormPhotoToken(int applicationId, TimeSpan? lifetime = null);
    bool ValidateFormPhotoToken(int applicationId, string? token);
}

/// <summary>
/// Generates and validates tamper-proof, time-limited tokens for photo URLs.
/// Allows browser &lt;img&gt; elements and PDF rendering engines to fetch protected
/// candidate photos without exposing master access credentials or relying on server session state.
/// </summary>
public sealed class PhotoTokenService : IPhotoTokenService
{
    private readonly byte[] _key;
    private readonly TimeSpan _defaultLifetime = TimeSpan.FromMinutes(30);

    public PhotoTokenService(IConfiguration configuration)
    {
        var keyString = configuration["Jwt:Key"]
            ?? throw new InvalidOperationException("Jwt:Key is required to sign photo tokens.");
        _key = Encoding.UTF8.GetBytes(keyString);
    }

    public string GenerateCandidatePhotoToken(int candidateId, TimeSpan? lifetime = null)
        => GenerateToken("c", candidateId, lifetime ?? _defaultLifetime);

    public bool ValidateCandidatePhotoToken(int candidateId, string? token)
        => ValidateToken("c", candidateId, token);

    public string GenerateFormPhotoToken(int applicationId, TimeSpan? lifetime = null)
        => GenerateToken("f", applicationId, lifetime ?? _defaultLifetime);

    public bool ValidateFormPhotoToken(int applicationId, string? token)
        => ValidateToken("f", applicationId, token);

    private string GenerateToken(string type, int id, TimeSpan lifetime)
    {
        var exp = DateTimeOffset.UtcNow.Add(lifetime).ToUnixTimeSeconds();
        var payload = $"{type}:{id}:{exp}";
        var payloadBytes = Encoding.UTF8.GetBytes(payload);

        using var hmac = new HMACSHA256(_key);
        var hash = hmac.ComputeHash(payloadBytes);

        return $"{WebEncoders.Base64UrlEncode(payloadBytes)}.{WebEncoders.Base64UrlEncode(hash)}";
    }

    private bool ValidateToken(string expectedType, int expectedId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        var parts = token.Split('.');
        if (parts.Length != 2) return false;

        try
        {
            var payloadBytes = WebEncoders.Base64UrlDecode(parts[0]);
            var providedHash = WebEncoders.Base64UrlDecode(parts[1]);

            using var hmac = new HMACSHA256(_key);
            var computedHash = hmac.ComputeHash(payloadBytes);

            if (!CryptographicOperations.FixedTimeEquals(computedHash, providedHash))
                return false;

            var payload = Encoding.UTF8.GetString(payloadBytes);
            var segments = payload.Split(':');
            if (segments.Length != 3) return false;

            var type = segments[0];
            if (type != expectedType) return false;

            if (!int.TryParse(segments[1], out var id) || id != expectedId) return false;

            if (!long.TryParse(segments[2], out var exp)) return false;

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (exp < now) return false;

            return true;
        }
        catch
        {
            return false;
        }
    }
}
