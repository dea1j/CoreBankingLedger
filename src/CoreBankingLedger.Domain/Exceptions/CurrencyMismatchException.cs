using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Domain.Exceptions;

public class CurrencyMismatchException : Exception
{
    public Currency ExpectedCurrency { get; }
    public Currency ActualCurrency { get; }

    public CurrencyMismatchException(Currency expectedCurrency, Currency actualCurrency)
        : base($"Currency mismatch. Expected {expectedCurrency}, but received {actualCurrency}.")
    {
        ExpectedCurrency = expectedCurrency;
        ActualCurrency = actualCurrency;
    }

    public CurrencyMismatchException(Currency expectedCurrency, Currency actualCurrency, string message)
        : base(message)
    {
        ExpectedCurrency = expectedCurrency;
        ActualCurrency = actualCurrency;
    }
}
