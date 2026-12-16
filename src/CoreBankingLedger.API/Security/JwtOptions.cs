namespace CoreBankingLedger.API.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Authentication:Jwt";
    public const int MinimumSigningKeyByteLength = 32;

    public string Issuer { get; set; } = "CoreBankingLedger";

    public string Audience { get; set; } = "CoreBankingLedger.API";

    public string? SigningKey { get; set; }

    public string? Authority { get; set; }

    public bool RequireHttpsMetadata { get; set; } = true;
}
