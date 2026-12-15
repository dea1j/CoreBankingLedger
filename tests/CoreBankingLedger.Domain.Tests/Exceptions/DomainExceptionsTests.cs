using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Exceptions;

public class DomainExceptionsTests
{
    [Fact]
    public void InsufficientFundsException_ShouldSetPropertiesAndFormattedMessage()
    {
        var accountId = Guid.NewGuid();

        var exception = new InsufficientFundsException(accountId, 150.75m, 42.50m);

        exception.Should().BeAssignableTo<Exception>();
        exception.AccountId.Should().Be(accountId);
        exception.RequestedAmount.Should().Be(150.75m);
        exception.AvailableBalance.Should().Be(42.50m);
        exception.Message.Should().Contain("Insufficient funds.");
        exception.Message.Should().Contain(accountId.ToString());
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void ConcurrencyException_SingleArgConstructor_ShouldSetEntityIdAndDefaultMessage()
    {
        var entityId = Guid.NewGuid();

        var exception = new ConcurrencyException(entityId);

        exception.Should().BeAssignableTo<Exception>();
        exception.EntityId.Should().Be(entityId);
        exception.Message.Should().Be(
            $"Concurrency conflict detected for entity {entityId}. The record has been modified by another transaction.");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void ConcurrencyException_WithInnerException_ShouldSetEntityIdMessageAndInnerException()
    {
        var entityId = Guid.NewGuid();
        var inner = new TimeoutException("Row lock conflict");

        var exception = new ConcurrencyException(entityId, inner);

        exception.EntityId.Should().Be(entityId);
        exception.Message.Should().Be(
            $"Concurrency conflict detected for entity {entityId}. The record has been modified by another transaction.");
        exception.InnerException.Should().BeSameAs(inner);
    }

    [Fact]
    public void CurrencyMismatchException_DefaultMessageConstructor_ShouldSetCurrenciesAndMessage()
    {
        var exception = new CurrencyMismatchException(Currency.USD, Currency.EUR);

        exception.Should().BeAssignableTo<Exception>();
        exception.ExpectedCurrency.Should().Be(Currency.USD);
        exception.ActualCurrency.Should().Be(Currency.EUR);
        exception.Message.Should().Be("Currency mismatch. Expected USD, but received EUR.");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void CurrencyMismatchException_CustomMessageConstructor_ShouldSetCurrenciesAndCustomMessage()
    {
        var customMessage = "Settlement account currency NGN does not match customer account GBP.";

        var exception = new CurrencyMismatchException(Currency.GBP, Currency.NGN, customMessage);

        exception.ExpectedCurrency.Should().Be(Currency.GBP);
        exception.ActualCurrency.Should().Be(Currency.NGN);
        exception.Message.Should().Be(customMessage);
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void InvalidTransferException_MessageConstructor_ShouldSetMessageAndNullInnerException()
    {
        var exception = new InvalidTransferException("Self-transfers are not permitted.");

        exception.Should().BeAssignableTo<Exception>();
        exception.Message.Should().Be("Self-transfers are not permitted.");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void InvalidTransferException_WithInnerException_ShouldSetMessageAndInnerException()
    {
        var inner = new InvalidOperationException("Account state violation");

        var exception = new InvalidTransferException("Transfer rejected.", inner);

        exception.Message.Should().Be("Transfer rejected.");
        exception.InnerException.Should().BeSameAs(inner);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-75.50, 1)]
    [InlineData(25.25, 2)]
    public void UnbalancedTransactionException_ShouldSetPropertiesAndFormattedMessage(
        decimal netAmount,
        int entryCount)
    {
        var transactionId = Guid.NewGuid();

        var exception = new UnbalancedTransactionException(transactionId, netAmount, entryCount);

        exception.Should().BeAssignableTo<Exception>();
        exception.TransactionId.Should().Be(transactionId);
        exception.NetAmount.Should().Be(netAmount);
        exception.EntryCount.Should().Be(entryCount);
        exception.Message.Should().Be(
            $"Transaction {transactionId} is unbalanced. Entry count: {entryCount}, net amount: {netAmount}.");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void DuplicateResourceException_MessageOnly_ShouldDefaultConstraintNameAndInnerExceptionToNull()
    {
        var exception = new DuplicateResourceException("Transaction reference already exists.");

        exception.Should().BeAssignableTo<Exception>();
        exception.Message.Should().Be("Transaction reference already exists.");
        exception.ConstraintName.Should().BeNull();
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void DuplicateResourceException_WithConstraintName_ShouldPreserveConstraintNameAndNullInnerException()
    {
        var exception = new DuplicateResourceException(
            "Duplicate account number.",
            constraintName: "IX_Accounts_AccountNumber");

        exception.Message.Should().Be("Duplicate account number.");
        exception.ConstraintName.Should().Be("IX_Accounts_AccountNumber");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void DuplicateResourceException_WithConstraintNameAndInnerException_ShouldPreserveAllProperties()
    {
        var inner = new InvalidOperationException("23505 unique_violation");

        var exception = new DuplicateResourceException(
            "Duplicate transaction reference.",
            constraintName: "IX_Transactions_Reference",
            innerException: inner);

        exception.Message.Should().Be("Duplicate transaction reference.");
        exception.ConstraintName.Should().Be("IX_Transactions_Reference");
        exception.InnerException.Should().BeSameAs(inner);
    }

    [Fact]
    public void DuplicateResourceException_WithInnerExceptionAndNullConstraintName_ShouldPreserveInnerException()
    {
        var inner = new InvalidOperationException("Unique key conflict");

        var exception = new DuplicateResourceException(
            "Duplicate resource detected.",
            innerException: inner);

        exception.Message.Should().Be("Duplicate resource detected.");
        exception.ConstraintName.Should().BeNull();
        exception.InnerException.Should().BeSameAs(inner);
    }
}
