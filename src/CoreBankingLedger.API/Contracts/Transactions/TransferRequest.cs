using System.Text.Json;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.API.Contracts.Transactions;

public sealed record TransferRequest(
    Guid SourceAccountId,
    Guid DestinationAccountId,
    decimal Amount,
    Currency Currency,
    string? Reference = null,
    string? Description = null,
    JsonElement? Metadata = null);
