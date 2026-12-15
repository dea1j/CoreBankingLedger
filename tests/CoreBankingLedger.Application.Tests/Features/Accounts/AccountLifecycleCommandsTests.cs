using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Accounts.ActivateAccount;
using CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CoreBankingLedger.Application.Tests.Features.Accounts;

public class AccountLifecycleCommandsTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();

    private DeactivateAccountCommandHandler CreateDeactivateHandler() =>
        new(_accountRepositoryMock.Object, _unitOfWorkMock.Object);

    private ActivateAccountCommandHandler CreateActivateHandler() =>
        new(_accountRepositoryMock.Object, _unitOfWorkMock.Object);

    #region DeactivateAccount Handler Tests

    [Fact]
    public async Task DeactivateAccount_WhenActiveZeroBalanceCustomerAccount_ShouldDeactivateUpdateAndSave()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-5000000001", Currency.USD);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(1);

        var handler = CreateDeactivateHandler();

        var result = await handler.Handle(new DeactivateAccountCommand(account.Id), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(account.Id);
        result.Value.IsActive.Should().BeFalse();
        result.Value.UpdatedAtUtc.Should().NotBeNull();
        account.IsActive.Should().BeFalse();

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(account.Id, cts.Token), Times.Once);
        _accountRepositoryMock.Verify(r => r.Update(account), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    [Fact]
    public async Task DeactivateAccount_WhenAccountNotFound_ShouldReturnNotFound()
    {
        var missingId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(missingId, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = CreateDeactivateHandler();

        var result = await handler.Handle(new DeactivateAccountCommand(missingId), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement)]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public async Task DeactivateAccount_WhenSystemAccount_ShouldReturnBusinessRuleFailureWithoutPersisting(AccountType systemType)
    {
        var systemAccount = Account.CreateSystemAccount($"SYS-{systemType}-USD", Currency.USD, systemType);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(systemAccount.Id, cts.Token))
            .ReturnsAsync(systemAccount);

        var handler = CreateDeactivateHandler();

        var result = await handler.Handle(new DeactivateAccountCommand(systemAccount.Id), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.SystemAccountNotModifiable");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        systemAccount.IsActive.Should().BeTrue();

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeactivateAccount_WhenAlreadyInactiveCustomerAccount_ShouldReturnSuccessIdempotentlyWithoutWriting()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-5000000002", Currency.USD);
        account.Deactivate();
        var originalUpdatedAt = account.UpdatedAtUtc;
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        var handler = CreateDeactivateHandler();

        var result = await handler.Handle(new DeactivateAccountCommand(account.Id), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(account.Id);
        result.Value.IsActive.Should().BeFalse();
        result.Value.UpdatedAtUtc.Should().Be(originalUpdatedAt);

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeactivateAccount_WhenBalanceIsNonZero_ShouldReturnBusinessRuleFailureWithoutThrowingOrWriting()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-5000000003", Currency.USD);
        account.Credit(150.25m);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        var handler = CreateDeactivateHandler();

        var result = await handler.Handle(new DeactivateAccountCommand(account.Id), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NonZeroBalance");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain("150.25");
        account.IsActive.Should().BeTrue();

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeactivateAccount_WhenConcurrencyExceptionOccurs_ShouldReturnConcurrencyConflict()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-5000000004", Currency.USD);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(account.Id));

        var handler = CreateDeactivateHandler();

        var result = await handler.Handle(new DeactivateAccountCommand(account.Id), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.ConcurrencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain(account.Id.ToString());
    }

    #endregion

    #region ActivateAccount Handler Tests

    [Fact]
    public async Task ActivateAccount_WhenInactiveCustomerAccount_ShouldActivateUpdateAndSave()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-6000000001", Currency.USD);
        account.Deactivate();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(1);

        var handler = CreateActivateHandler();

        var result = await handler.Handle(new ActivateAccountCommand(account.Id), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(account.Id);
        result.Value.IsActive.Should().BeTrue();
        result.Value.UpdatedAtUtc.Should().NotBeNull();
        account.IsActive.Should().BeTrue();

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(account.Id, cts.Token), Times.Once);
        _accountRepositoryMock.Verify(r => r.Update(account), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    [Fact]
    public async Task ActivateAccount_WhenAccountNotFound_ShouldReturnNotFound()
    {
        var missingId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(missingId, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = CreateActivateHandler();

        var result = await handler.Handle(new ActivateAccountCommand(missingId), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement)]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public async Task ActivateAccount_WhenSystemAccount_ShouldReturnBusinessRuleFailureWithoutPersisting(AccountType systemType)
    {
        var systemAccount = Account.CreateSystemAccount($"SYS-{systemType}-EUR", Currency.EUR, systemType);
        systemAccount.Deactivate();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(systemAccount.Id, cts.Token))
            .ReturnsAsync(systemAccount);

        var handler = CreateActivateHandler();

        var result = await handler.Handle(new ActivateAccountCommand(systemAccount.Id), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.SystemAccountNotModifiable");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        systemAccount.IsActive.Should().BeFalse();

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ActivateAccount_WhenAlreadyActiveCustomerAccount_ShouldReturnSuccessIdempotentlyWithoutWriting()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-6000000002", Currency.USD);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        var handler = CreateActivateHandler();

        var result = await handler.Handle(new ActivateAccountCommand(account.Id), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(account.Id);
        result.Value.IsActive.Should().BeTrue();
        result.Value.UpdatedAtUtc.Should().BeNull();

        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ActivateAccount_WhenConcurrencyExceptionOccurs_ShouldReturnConcurrencyConflict()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-6000000003", Currency.USD);
        account.Deactivate();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(account.Id));

        var handler = CreateActivateHandler();

        var result = await handler.Handle(new ActivateAccountCommand(account.Id), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.ConcurrencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain(account.Id.ToString());
    }

    #endregion

    #region Validation & Pipeline Tests

    [Fact]
    public void LifecycleValidators_WhenAccountIdIsEmpty_ShouldFail()
    {
        var deactivateValidator = new DeactivateAccountCommandValidator();
        var activateValidator = new ActivateAccountCommandValidator();

        var deactivateResult = deactivateValidator.Validate(new DeactivateAccountCommand(Guid.Empty));
        var activateResult = activateValidator.Validate(new ActivateAccountCommand(Guid.Empty));

        deactivateResult.IsValid.Should().BeFalse();
        deactivateResult.Errors.Should().ContainSingle(e => e.PropertyName == nameof(DeactivateAccountCommand.AccountId));

        activateResult.IsValid.Should().BeFalse();
        activateResult.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ActivateAccountCommand.AccountId));
    }

    [Fact]
    public void LifecycleValidators_WhenAccountIdIsValid_ShouldPass()
    {
        var deactivateValidator = new DeactivateAccountCommandValidator();
        var activateValidator = new ActivateAccountCommandValidator();

        deactivateValidator.Validate(new DeactivateAccountCommand(Guid.NewGuid())).IsValid.Should().BeTrue();
        activateValidator.Validate(new ActivateAccountCommand(Guid.NewGuid())).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task MediatRPipeline_WhenLifecycleCommandsAreInvalid_ShouldShortCircuitWithoutCallingRepository()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => _unitOfWorkMock.Object);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var deactivateResult = await sender.Send(new DeactivateAccountCommand(Guid.Empty));
        var activateResult = await sender.Send(new ActivateAccountCommand(Guid.Empty));

        deactivateResult.IsFailure.Should().BeTrue();
        deactivateResult.Error.Type.Should().Be(ErrorType.Validation);

        activateResult.IsFailure.Should().BeTrue();
        activateResult.Error.Type.Should().Be(ErrorType.Validation);

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MediatRPipeline_WhenLifecycleCommandsAreValid_ShouldDeactivateAndReactivateAccount()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-8888888888", Currency.USD);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => _unitOfWorkMock.Object);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var deactivateResult = await sender.Send(new DeactivateAccountCommand(account.Id));
        deactivateResult.IsSuccess.Should().BeTrue();
        deactivateResult.Value.IsActive.Should().BeFalse();

        var activateResult = await sender.Send(new ActivateAccountCommand(account.Id));
        activateResult.IsSuccess.Should().BeTrue();
        activateResult.Value.IsActive.Should().BeTrue();
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public async Task LifecycleHandlerConstructorsAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actDeactivateRepo = () => new DeactivateAccountCommandHandler(null!, _unitOfWorkMock.Object);
        var actDeactivateUow = () => new DeactivateAccountCommandHandler(_accountRepositoryMock.Object, null!);
        var actActivateRepo = () => new ActivateAccountCommandHandler(null!, _unitOfWorkMock.Object);
        var actActivateUow = () => new ActivateAccountCommandHandler(_accountRepositoryMock.Object, null!);

        actDeactivateRepo.Should().Throw<ArgumentNullException>();
        actDeactivateUow.Should().Throw<ArgumentNullException>();
        actActivateRepo.Should().Throw<ArgumentNullException>();
        actActivateUow.Should().Throw<ArgumentNullException>();

        var deactivateHandler = CreateDeactivateHandler();
        var activateHandler = CreateActivateHandler();

        await FluentActions.Awaiting(() => deactivateHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => activateHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion
}
