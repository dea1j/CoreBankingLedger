namespace CoreBankingLedger.API.Security;

public static class LedgerScopes
{
    public const string Read = "ledger:read";
    public const string Write = "ledger:write";
    public const string Admin = "ledger:admin";
    public const string AdminRole = "Admin";
}
