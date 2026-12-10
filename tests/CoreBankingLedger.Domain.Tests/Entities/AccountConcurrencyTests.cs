using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Entities;

public class AccountConcurrencyTests
{
    [Fact]
    public void Create_ShouldInitializeUintVersionToZero()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-10001", Currency.USD);

        account.Version.Should().Be(0u);
    }

    [Fact]
    public void Account_VersionProperty_ShouldBeUintWithPrivateSetter()
    {
        var versionProperty = typeof(Account).GetProperty(nameof(Account.Version));

        versionProperty.Should().NotBeNull();
        versionProperty!.PropertyType.Should().Be(typeof(uint));
        versionProperty.GetMethod.Should().NotBeNull();
        versionProperty.GetMethod!.IsPublic.Should().BeTrue();
        versionProperty.SetMethod.Should().NotBeNull();
        versionProperty.SetMethod!.IsPrivate.Should().BeTrue();
        typeof(Account).GetProperty("RowVersion").Should().BeNull();
    }

    [Fact]
    public void ConcurrencyException_WithEntityIdOnly_ShouldSetEntityIdAndMessage()
    {
        var entityId = Guid.NewGuid();

        var exception = new ConcurrencyException(entityId);

        exception.EntityId.Should().Be(entityId);
        exception.Message.Should().Be(
            $"Concurrency conflict detected for entity {entityId}. The record has been modified by another transaction.");
        exception.InnerException.Should().BeNull();
    }

    [Fact]
    public void ConcurrencyException_WithInnerException_ShouldPreserveEntityIdMessageAndInnerException()
    {
        var entityId = Guid.NewGuid();
        var inner = new InvalidOperationException("Database concurrency failure");

        var exception = new ConcurrencyException(entityId, inner);

        exception.EntityId.Should().Be(entityId);
        exception.Message.Should().Be(
            $"Concurrency conflict detected for entity {entityId}. The record has been modified by another transaction.");
        exception.InnerException.Should().BeSameAs(inner);
    }
}
