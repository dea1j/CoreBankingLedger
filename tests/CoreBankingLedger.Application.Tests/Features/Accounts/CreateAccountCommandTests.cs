using System.Text.RegularExpressions;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Accounts.CreateAccount;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CoreBankingLedger.Application.Tests.Features.Accounts;

public class CreateAccountCommandTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();
    private readonly Mock<IAccountNumberGenerator> _accountNumberGeneratorMock = new();
    private readonly CreateAccountCommandValidator _validator = new();

    private CreateAccountCommandHandler CreateHandler() =>
        new(_accountRepositoryMock.Object, _unitOfWorkMock.Object, _accountNumberGeneratorMock.Object);

    #region AccountNumberGenerator Tests

    [Theory]
    [InlineData(Currency.USD)]
    [InlineData(Currency.EUR)]
    [InlineData(Currency.GBP)]
    [InlineData(Currency.NGN)]
    public void AccountNumberGenerator_Generate_ShouldProduceInstitutionalFormatWithinLimits(Currency currency)
    {
        var generator = new AccountNumberGenerator();

        var accountNumber = generator.Generate(currency);

        accountNumber.Length.Should().BeLessOrEqualTo(CreateAccountCommandValidator.MaxAccountNumberLength);
        accountNumber.Should().MatchRegex($"^CBL-{currency}-\\d{{10}}$");
        Regex.IsMatch(accountNumber, "^[A-Za-z0-9\\-]+$").Should().BeTrue();
    }

    [Fact]
    public void AccountNumberGenerator_Generate_ShouldProduceHighEntropyUniqueValues()
    {
        var generator = new AccountNumberGenerator();

        var generated = Enumerable.Range(0, 100)
            .Select(_ => generator.Generate(Currency.USD))
            .ToHashSet(StringComparer.Ordinal);

        generated.Should().HaveCount(100);
    }

    [Fact]
    public void AccountNumberGenerator_Generate_WhenCurrencyIsUndefined_ShouldThrowArgumentOutOfRangeException()
    {
        var generator = new AccountNumberGenerator();

        var act = () => generator.Generate((Currency)999);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    #endregion

    #region Handler Happy Path Tests

    [Fact]
    public async Task Handle_WhenExplicitAccountNumberProvided_ShouldTrimCheckPersistAndReturnAccountDto()
    {
        var userId = Guid.NewGuid();
        var command = new CreateAccountCommand(userId, Currency.USD, "  ACC-USD-001  ");
        Account? persistedAccount = null;

        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("ACC-USD-001", cts.Token))
            .ReturnsAsync(false);

        _accountRepositoryMock
            .Setup(r => r.Add(It.IsAny<Account>()))
            .Callback<Account>(a => persistedAccount = a);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(1);

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        persistedAccount.Should().NotBeNull();

        result.Value.Id.Should().Be(persistedAccount!.Id);
        result.Value.UserId.Should().Be(userId);
        result.Value.AccountNumber.Should().Be("ACC-USD-001");
        result.Value.Currency.Should().Be(Currency.USD);
        result.Value.Type.Should().Be(AccountType.Customer);
        result.Value.CurrentBalance.Should().Be(0m);
        result.Value.IsActive.Should().BeTrue();
        result.Value.CreatedAtUtc.Should().Be(persistedAccount.CreatedAtUtc);
        result.Value.UpdatedAtUtc.Should().BeNull();

        _accountNumberGeneratorMock.Verify(g => g.Generate(It.IsAny<Currency>()), Times.Never);
        _accountRepositoryMock.Verify(r => r.ExistsByAccountNumberAsync("ACC-USD-001", cts.Token), Times.Once);
        _accountRepositoryMock.Verify(r => r.Add(persistedAccount), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenAccountNumberIsNull_ShouldAutoGeneratePersistAndReturnAccountDto()
    {
        var userId = Guid.NewGuid();
        var command = new CreateAccountCommand(userId, Currency.EUR);
        using var cts = new CancellationTokenSource();

        _accountNumberGeneratorMock
            .Setup(g => g.Generate(Currency.EUR))
            .Returns("CBL-EUR-1234567890");

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("CBL-EUR-1234567890", cts.Token))
            .ReturnsAsync(false);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(1);

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(userId);
        result.Value.AccountNumber.Should().Be("CBL-EUR-1234567890");
        result.Value.Currency.Should().Be(Currency.EUR);
        result.Value.Type.Should().Be(AccountType.Customer);
        result.Value.CurrentBalance.Should().Be(0m);
        result.Value.IsActive.Should().BeTrue();

        _accountNumberGeneratorMock.Verify(g => g.Generate(Currency.EUR), Times.Once);
        _accountRepositoryMock.Verify(r => r.ExistsByAccountNumberAsync("CBL-EUR-1234567890", cts.Token), Times.Once);
        _accountRepositoryMock.Verify(r => r.Add(It.Is<Account>(a => a.AccountNumber == "CBL-EUR-1234567890")), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    #endregion

    #region Collision Retry & Duplicate Handling Tests

    [Fact]
    public async Task Handle_WhenGeneratedAccountNumberCollidesThenSucceeds_ShouldRetryAndCreateAccount()
    {
        var userId = Guid.NewGuid();
        var command = new CreateAccountCommand(userId, Currency.GBP);
        using var cts = new CancellationTokenSource();

        _accountNumberGeneratorMock
            .SetupSequence(g => g.Generate(Currency.GBP))
            .Returns("CBL-GBP-0000000001")
            .Returns("CBL-GBP-0000000002")
            .Returns("CBL-GBP-0000000003");

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("CBL-GBP-0000000001", cts.Token))
            .ReturnsAsync(true);
        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("CBL-GBP-0000000002", cts.Token))
            .ReturnsAsync(true);
        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("CBL-GBP-0000000003", cts.Token))
            .ReturnsAsync(false);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(1);

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.AccountNumber.Should().Be("CBL-GBP-0000000003");
        _accountNumberGeneratorMock.Verify(g => g.Generate(Currency.GBP), Times.Exactly(3));
        _accountRepositoryMock.Verify(r => r.Add(It.Is<Account>(a => a.AccountNumber == "CBL-GBP-0000000003")), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenAllFiveGenerationAttemptsCollide_ShouldReturnNumberGenerationFailedConflict()
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.NGN);
        using var cts = new CancellationTokenSource();

        _accountNumberGeneratorMock
            .Setup(g => g.Generate(Currency.NGN))
            .Returns("CBL-NGN-9999999999");

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("CBL-NGN-9999999999", cts.Token))
            .ReturnsAsync(true);

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NumberGenerationFailed");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        _accountNumberGeneratorMock.Verify(g => g.Generate(Currency.NGN), Times.Exactly(CreateAccountCommandHandler.MaxGenerationAttempts));
        _accountRepositoryMock.Verify(r => r.ExistsByAccountNumberAsync("CBL-NGN-9999999999", cts.Token), Times.Exactly(CreateAccountCommandHandler.MaxGenerationAttempts));
        _accountRepositoryMock.Verify(r => r.Add(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenExplicitAccountNumberAlreadyExists_ShouldReturnDuplicateConflictWithoutPersisting()
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD, "  ACC-DUP-01  ");
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("ACC-DUP-01", cts.Token))
            .ReturnsAsync(true);

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.DuplicateAccountNumber");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("ACC-DUP-01");

        _accountNumberGeneratorMock.Verify(g => g.Generate(It.IsAny<Currency>()), Times.Never);
        _accountRepositoryMock.Verify(r => r.Add(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenSaveChangesThrowsDuplicateResourceException_ShouldReturnDuplicateConflict()
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD, "ACC-RACE-01");
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("ACC-RACE-01", cts.Token))
            .ReturnsAsync(false);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique constraint violation", "IX_Accounts_AccountNumber"));

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.DuplicateAccountNumber");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("ACC-RACE-01");
    }

    [Fact]
    public async Task Handle_WhenAutoGeneratedAccountHitsDuplicateResourceRace_ShouldReturnDuplicateConflict()
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD);
        using var cts = new CancellationTokenSource();

        _accountNumberGeneratorMock
            .Setup(g => g.Generate(Currency.USD))
            .Returns("CBL-USD-1122334455");

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync("CBL-USD-1122334455", cts.Token))
            .ReturnsAsync(false);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique constraint violation"));

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.DuplicateAccountNumber");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("CBL-USD-1122334455");
    }

    #endregion

    #region Validation & Pipeline Tests

    [Theory]
    [InlineData(null)]
    [InlineData("A")]
    [InlineData("-")]
    [InlineData("ACC-001")]
    [InlineData("  ACC-001  ")]
    [InlineData("abcXYZ0123-999")]
    public void Validator_WhenCommandIsValid_ShouldPass(string? accountNumber)
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD, accountNumber);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenTrimmedAccountNumberIsExactlyMaxLength_ShouldPass()
    {
        var exactLengthPadded = "  " + new string('A', CreateAccountCommandValidator.MaxAccountNumberLength) + "  ";
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.EUR, exactLengthPadded);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenUserIdIsEmpty_ShouldFail()
    {
        var command = new CreateAccountCommand(Guid.Empty, Currency.USD);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(CreateAccountCommand.UserId));
    }

    [Theory]
    [InlineData((Currency)0)]
    [InlineData((Currency)(-1))]
    [InlineData((Currency)999)]
    public void Validator_WhenCurrencyIsInvalid_ShouldFail(Currency invalidCurrency)
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), invalidCurrency);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(CreateAccountCommand.Currency));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_WhenAccountNumberIsEmptyOrWhitespace_ShouldFail(string accountNumber)
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD, accountNumber);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(CreateAccountCommand.AccountNumber));
    }

    [Fact]
    public void Validator_WhenTrimmedAccountNumberExceedsMaxLength_ShouldFail()
    {
        var tooLong = new string('A', CreateAccountCommandValidator.MaxAccountNumberLength + 1);
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD, tooLong);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e =>
            e.PropertyName == nameof(CreateAccountCommand.AccountNumber)
            && e.ErrorMessage.Contains("50"));
    }

    [Theory]
    [InlineData("ACC 001")]
    [InlineData("ACC_001")]
    [InlineData("ACC@001")]
    [InlineData("ACC/001")]
    [InlineData("@ACC001")]
    [InlineData("ACC001!")]
    [InlineData("ACC-001\nACC-002")]
    public void Validator_WhenAccountNumberContainsInvalidCharacters_ShouldFail(string invalidAccountNumber)
    {
        var command = new CreateAccountCommand(Guid.NewGuid(), Currency.USD, invalidAccountNumber);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(CreateAccountCommand.AccountNumber));
    }

    [Fact]
    public async Task MediatRPipeline_WhenCreateAccountCommandIsInvalid_ShouldShortCircuitAndReturnValidationFailure()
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

        var result = await sender.Send(new CreateAccountCommand(Guid.Empty, (Currency)999, "INVALID_ACC!"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.Failed");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().ContainKeys(
            nameof(CreateAccountCommand.UserId),
            nameof(CreateAccountCommand.Currency),
            nameof(CreateAccountCommand.AccountNumber));

        _accountRepositoryMock.Verify(
            r => r.ExistsByAccountNumberAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task MediatRPipeline_WhenCreateAccountCommandIsValid_ShouldInvokeHandlerAndReturnCreatedAccount()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => _unitOfWorkMock.Object);

        _accountRepositoryMock
            .Setup(r => r.ExistsByAccountNumberAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var userId = Guid.NewGuid();
        var result = await sender.Send(new CreateAccountCommand(userId, Currency.USD));

        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(userId);
        result.Value.Currency.Should().Be(Currency.USD);
        result.Value.AccountNumber.Should().MatchRegex(@"^CBL-USD-\d{10}$");
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public void AccountDto_FromEntity_WhenAccountIsNull_ShouldThrowArgumentNullException()
    {
        var act = () => AccountDto.FromEntity(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task HandlerConstructorAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actRepo = () => new CreateAccountCommandHandler(null!, _unitOfWorkMock.Object, _accountNumberGeneratorMock.Object);
        var actUow = () => new CreateAccountCommandHandler(_accountRepositoryMock.Object, null!, _accountNumberGeneratorMock.Object);
        var actGen = () => new CreateAccountCommandHandler(_accountRepositoryMock.Object, _unitOfWorkMock.Object, null!);

        actRepo.Should().Throw<ArgumentNullException>();
        actUow.Should().Throw<ArgumentNullException>();
        actGen.Should().Throw<ArgumentNullException>();

        var handler = CreateHandler();
        await FluentActions.Awaiting(() => handler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion
}
