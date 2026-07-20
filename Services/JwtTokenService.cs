using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using TapMood.Api.Models;

namespace TapMood.Api.Services;

public sealed class JwtTokenService(IConfiguration configuration)
{
    public string Create(User user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(GetSecret()));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim("name", user.DisplayName)
        };
        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"] ?? "TapMood",
            audience: configuration["Jwt:Audience"] ?? "TapMood",
            claims: claims,
            expires: DateTime.UtcNow.AddDays(30),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string GetSecret()
    {
        return configuration["Jwt:Secret"] ??
               "tapmood-development-secret-change-before-production-32bytes";
    }
}
