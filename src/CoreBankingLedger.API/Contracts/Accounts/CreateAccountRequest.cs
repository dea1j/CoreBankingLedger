using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.API.Contracts.Accounts;

public sealed record CreateAccountRequest(
    Guid UserId,
    Currency Currency,
    string? AccountNumber = null);
