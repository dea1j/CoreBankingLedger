using CoreBankingLedger.Domain.Enums;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Enums;

public class DomainEnumsTests
{
    [Theory]
    [InlineData(Currency.USD, 840)]
    [InlineData(Currency.EUR, 978)]
    [InlineData(Currency.GBP, 826)]
    [InlineData(Currency.NGN, 566)]
    public void Currency_ShouldUseIso4217NumericCodes(Currency currency, int expectedIso4217Code)
    {
        ((int)currency).Should().Be(expectedIso4217Code);
    }

    [Fact]
    public void Currency_ShouldContainExactlyFourSupportedCurrencies()
    {
        Enum.GetValues<Currency>().Should().BeEquivalentTo(
        [
            Currency.USD,
            Currency.EUR,
            Currency.GBP,
            Currency.NGN
        ]);
    }

    [Theory]
    [InlineData(TransactionType.Deposit, 1)]
    [InlineData(TransactionType.Withdrawal, 2)]
    [InlineData(TransactionType.Transfer, 3)]
    [InlineData(TransactionType.Fee, 4)]
    [InlineData(TransactionType.Reversal, 5)]
    public void TransactionType_ShouldHaveExpectedUnderlyingValues(TransactionType type, int expectedValue)
    {
        ((int)type).Should().Be(expectedValue);
    }

    [Fact]
    public void TransactionType_ShouldContainExactlyFiveDefinedTypes()
    {
        Enum.GetValues<TransactionType>().Should().BeEquivalentTo(
        [
            TransactionType.Deposit,
            TransactionType.Withdrawal,
            TransactionType.Transfer,
            TransactionType.Fee,
            TransactionType.Reversal
        ]);
    }

    [Theory]
    [InlineData(AccountType.Customer, 1)]
    [InlineData(AccountType.SystemSettlement, 2)]
    [InlineData(AccountType.FeeRevenue, 3)]
    [InlineData(AccountType.Suspense, 4)]
    public void AccountType_ShouldHaveExpectedUnderlyingValues(AccountType type, int expectedValue)
    {
        ((int)type).Should().Be(expectedValue);
    }

    [Fact]
    public void AccountType_ShouldContainExactlyFourDefinedTypes()
    {
        Enum.GetValues<AccountType>().Should().BeEquivalentTo(
        [
            AccountType.Customer,
            AccountType.SystemSettlement,
            AccountType.FeeRevenue,
            AccountType.Suspense
        ]);
    }
}
