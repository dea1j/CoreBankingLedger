using System.Text.Json;

namespace CoreBankingLedger.Application.Features.Transactions;

internal static class TransactionValidationHelpers
{
    public const int MaxDescriptionLength = 500;

    public static bool IsValidJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            using var _ = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
