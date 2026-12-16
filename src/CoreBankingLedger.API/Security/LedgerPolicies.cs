using System.Security.Claims;

namespace CoreBankingLedger.API.Security;

public static class LedgerPolicies
{
    public const string Read = "LedgerRead";
    public const string Write = "LedgerWrite";
    public const string Admin = "LedgerAdmin";

    private static readonly string[] ScopeClaimTypes =
    [
        "scope",
        "scp",
        "http://schemas.microsoft.com/identity/claims/scope"
    ];

    public static bool HasRequiredScopeOrAdmin(ClaimsPrincipal? user, params string[] acceptedScopes)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (user.IsInRole(LedgerScopes.AdminRole) || HasAdminRoleClaim(user))
        {
            return true;
        }

        foreach (var claim in user.Claims)
        {
            if (!IsScopeClaimType(claim.Type) || string.IsNullOrWhiteSpace(claim.Value))
            {
                continue;
            }

            var scopes = claim.Value.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (var scope in scopes)
            {
                if (string.Equals(scope, LedgerScopes.Admin, StringComparison.Ordinal))
                {
                    return true;
                }

                foreach (var accepted in acceptedScopes)
                {
                    if (string.Equals(scope, accepted, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsScopeClaimType(string claimType)
    {
        foreach (var scopeClaimType in ScopeClaimTypes)
        {
            if (string.Equals(claimType, scopeClaimType, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAdminRoleClaim(ClaimsPrincipal user) =>
        user.Claims.Any(c =>
            (string.Equals(c.Type, ClaimTypes.Role, StringComparison.OrdinalIgnoreCase)
             || string.Equals(c.Type, "role", StringComparison.OrdinalIgnoreCase)
             || string.Equals(c.Type, "roles", StringComparison.OrdinalIgnoreCase))
            && string.Equals(c.Value, LedgerScopes.AdminRole, StringComparison.Ordinal));
}
