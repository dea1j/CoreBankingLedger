using System.Globalization;
using System.Security.Cryptography;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Accounts;

public sealed class AccountNumberGenerator : IAccountNumberGenerator
{
    private const int FiveDigitExclusiveUpperBound = 100_000;

    public string Generate(Currency currency)
    {
        if (!Enum.IsDefined(currency))
        {
            throw new ArgumentOutOfRangeException(
                nameof(currency),
                currency,
                "Currency must be a valid supported currency.");
        }

        var high = RandomNumberGenerator.GetInt32(0, FiveDigitExclusiveUpperBound);
        var low = RandomNumberGenerator.GetInt32(0, FiveDigitExclusiveUpperBound);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"CBL-{currency}-{high:D5}{low:D5}");
    }
}
