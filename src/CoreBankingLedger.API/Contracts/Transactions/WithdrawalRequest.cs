using System.Text.Json;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.API.Contracts.Transactions;

public sealed record WithdrawalRequest(
    Guid AccountId,
    decimal Amount,
    Currency Currency,
    string? Reference = null,
    string? Description = null,
    JsonElement? Metadata = null);
