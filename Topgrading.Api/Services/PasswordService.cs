using System.Security.Cryptography;
using System.Text;

namespace Topgrading.Api.Services;

/// <summary>Password hashing, generation and the hashing of opaque tokens.</summary>
public sealed class PasswordService
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    /// <summary>
    /// A precomputed hash used when the e-mail is unknown, so a failed login costs the same
    /// time whether or not the account exists. Without it, response timing reveals which
    /// addresses are registered.
    /// </summary>
    private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword("dummy-password");

    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password);

    /// <summary>
    /// Verification never throws. A malformed stored hash — a manual seed, a migrated row, a
    /// future Argon2id value — would otherwise surface as a 500 while an unknown e-mail returns
    /// 401, which is a clean account-existence oracle and a denial of service for that account.
    /// </summary>
    public bool Verify(string password, string? hash)
    {
        var candidate = string.IsNullOrEmpty(hash) ? DummyHash : hash;

        try
        {
            // The dummy comparison still runs for an empty hash so the timing matches; its
            // result is then discarded.
            return BCrypt.Net.BCrypt.Verify(password, candidate) && !string.IsNullOrEmpty(hash);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            return false;
        }
    }

    /// <summary>Generates a password together with its hash and expiry, so callers never repeat the trio.</summary>
    public (string Plain, string Hash, DateTime ExpiresAt) GenerateCredential(TimeSpan validFor)
    {
        var plain = Generate();
        return (plain, Hash(plain), DateTime.UtcNow.Add(validFor));
    }

    /// <summary>
    /// Length is the rule that actually matters (NIST 800-63B); composition rules mostly push
    /// people towards predictable substitutions. What is worth blocking is reuse of the current
    /// password and the handful of strings attackers try first.
    /// </summary>
    /// <remarks>
    /// <c>reason</c> is in Spanish, unlike the rest of the messages here: the password screens
    /// render it verbatim as the correction the user has to make, so it is user-facing copy, not
    /// a developer string. It never names a field, a column or an internal rule.
    /// </remarks>
    public bool IsAcceptable(string candidate, string? currentHash, out string reason)
    {
        if (candidate.Length < MinimumPasswordLength)
        {
            reason = $"La contraseña debe tener al menos {MinimumPasswordLength} caracteres.";
            return false;
        }

        if (BannedPasswords.Contains(candidate))
        {
            reason = "Esa contraseña es demasiado común. Elija otra.";
            return false;
        }

        if (currentHash is not null && Verify(candidate, currentHash))
        {
            reason = "La contraseña nueva debe ser distinta de la actual.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public const int MinimumPasswordLength = 10;

    private static readonly HashSet<string> BannedPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "contrasena", "contraseña", "1234567890", "qwertyuiop",
        "assertive", "topgrading", "administrador", "reclutadora"
    };

    /// <summary>Burns the same CPU as a real verification for an account that does not exist.</summary>
    public void BurnVerification() => BCrypt.Net.BCrypt.Verify("dummy-password", DummyHash);

    /// <summary>Generates a readable password with no ambiguous characters (no O/0, l/1).</summary>
    public string Generate(int length = 12)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];

        return new string(chars);
    }

    /// <summary>Creates a URL-safe opaque token; only its hash is ever stored.</summary>
    public string GenerateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
               .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>SHA-256 hex. Tokens are random and high-entropy, so a fast hash is the right tool.</summary>
    public string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
