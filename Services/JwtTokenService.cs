using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class JwtTokenService(IConfiguration configuration)
{
    public TimeSpan AccessTokenLifetime => TimeSpan.FromMinutes(
        Math.Clamp(configuration.GetValue("Jwt:AccessTokenMinutes", 15), 5, 60));

    public string Create(User user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(GetSecret()));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim("name", user.DisplayName),
            new Claim("token_version", user.TokenVersion.ToString())
        };
        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"] ?? "TapMood",
            audience: configuration["Jwt:Audience"] ?? "TapMood",
            claims: claims,
            expires: DateTime.UtcNow.Add(AccessTokenLifetime),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string GetSecret()
    {
        return configuration["Jwt:Secret"] ??
               "tapmood-development-secret-change-before-production-32bytes";
    }
}
