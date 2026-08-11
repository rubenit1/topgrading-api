using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Services;

/// <summary>Issues access tokens. The refresh token is opaque and lives in the database.</summary>
public sealed class JwtService
{
    private readonly IConfiguration _config;

    public JwtService(IConfiguration config) => _config = config;

    public int AccessTokenMinutes => _config.GetValue("Jwt:AccessTokenMinutes", 30);
    public int RefreshTokenDays   => _config.GetValue("Jwt:RefreshTokenDays", 14);

    /// <summary>
    /// <paramref name="mustChangePassword"/> must always come from the database row being
    /// authenticated — never copied from a previous token. A token minted without the claim
    /// silently disables the first-login password lock.
    /// </summary>
    public string CreateAccessToken(int userId, string roleCode, bool mustChangePassword)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Role, roleCode),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        if (mustChangePassword)
            claims.Add(new Claim(AppClaim.PasswordChangeRequired, "true"));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));

        var token = new JwtSecurityToken(
            issuer:             _config["Jwt:Issuer"],
            audience:           _config["Jwt:Audience"],
            claims:             claims,
            expires:            DateTime.UtcNow.AddMinutes(AccessTokenMinutes),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
