using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CoreBankingLedger.API.Security;
using Microsoft.IdentityModel.Tokens;

namespace CoreBankingLedger.Integration.Tests.Infrastructure;

public sealed class TestJwtTokenGenerator
{
    public const string DefaultIssuer = "CoreBankingLedger";
    public const string DefaultAudience = "CoreBankingLedger.API";

    public TestJwtTokenGenerator(
        string? signingKey = null,
        string issuer = DefaultIssuer,
        string audience = DefaultAudience)
    {
        SigningKey = string.IsNullOrWhiteSpace(signingKey)
            ? GenerateSigningKey()
            : signingKey;
        Issuer = issuer;
        Audience = audience;
    }

    public string SigningKey { get; }

    public string Issuer { get; }

    public string Audience { get; }

    public static string GenerateSigningKey() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public string CreateToken(
        string subject,
        IEnumerable<string> scopes,
        TimeSpan? lifetime = null,
        string? signingKeyOverride = null,
        string? issuerOverride = null,
        string? audienceOverride = null,
        IEnumerable<Claim>? extraClaims = null,
        bool emitScopeAsSeparateClaims = false)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var claims = new List<Claim>();
        if (!string.IsNullOrWhiteSpace(subject))
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, subject));
        }

        claims.Add(new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")));

        var scopeList = scopes
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToArray();

        if (scopeList.Length > 0)
        {
            if (emitScopeAsSeparateClaims)
            {
                foreach (var scope in scopeList)
                {
                    claims.Add(new Claim("scp", scope));
                }
            }
            else
            {
                claims.Add(new Claim("scope", string.Join(' ', scopeList)));
            }
        }

        if (extraClaims is not null)
        {
            claims.AddRange(extraClaims);
        }

        var now = DateTime.UtcNow;
        var effectiveLifetime = lifetime ?? TimeSpan.FromMinutes(15);

        DateTime notBefore;
        DateTime expires;
        if (effectiveLifetime <= TimeSpan.Zero)
        {
            expires = now.Add(effectiveLifetime);
            notBefore = expires.AddMinutes(-5);
        }
        else
        {
            notBefore = now.AddMinutes(-1);
            expires = now.Add(effectiveLifetime);
        }

        var keyMaterial = signingKeyOverride ?? SigningKey;
        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(keyMaterial));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuerOverride ?? Issuer,
            audience: audienceOverride ?? Audience,
            claims: claims,
            notBefore: notBefore,
            expires: expires,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string CreateFullAccessToken(string subject = "test-actor") =>
        CreateToken(subject, [LedgerScopes.Read, LedgerScopes.Write, LedgerScopes.Admin]);
}
