using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Accounts.GetAccountById;
using CoreBankingLedger.Application.Features.Accounts.GetAccountByNumber;
using CoreBankingLedger.Application.Features.Accounts.GetUserAccounts;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CoreBankingLedger.Application.Tests.Features.Accounts;

public class GetAccountQueriesTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();

    #region GetAccountById Tests

    [Fact]
    public async Task GetAccountById_WhenAccountExists_ShouldReturnAccountDto()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-1000000001", Currency.USD);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        var handler = new GetAccountByIdQueryHandler(_accountRepositoryMock.Object);

        var result = await handler.Handle(new GetAccountByIdQuery(account.Id), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(account.Id);
        result.Value.UserId.Should().Be(account.UserId);
        result.Value.AccountNumber.Should().Be("CBL-USD-1000000001");
        result.Value.Currency.Should().Be(Currency.USD);
        result.Value.Type.Should().Be(AccountType.Customer);
        result.Value.CurrentBalance.Should().Be(0m);
        result.Value.IsActive.Should().BeTrue();
        result.Value.CreatedAtUtc.Should().Be(account.CreatedAtUtc);
        result.Value.UpdatedAtUtc.Should().Be(account.UpdatedAtUtc);

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(account.Id, cts.Token), Times.Once);
    }

    [Fact]
    public async Task GetAccountById_WhenAccountDoesNotExist_ShouldReturnNotFound()
    {
        var missingId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(missingId, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = new GetAccountByIdQueryHandler(_accountRepositoryMock.Object);

        var result = await handler.Handle(new GetAccountByIdQuery(missingId), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain(missingId.ToString());
    }

    [Fact]
    public void GetAccountByIdValidator_WhenAccountIdIsEmpty_ShouldFail()
    {
        var validator = new GetAccountByIdQueryValidator();

        var result = validator.Validate(new GetAccountByIdQuery(Guid.Empty));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetAccountByIdQuery.AccountId));
    }

    [Fact]
    public void GetAccountByIdValidator_WhenAccountIdIsValid_ShouldPass()
    {
        var validator = new GetAccountByIdQueryValidator();

        var result = validator.Validate(new GetAccountByIdQuery(Guid.NewGuid()));

        result.IsValid.Should().BeTrue();
    }

    #endregion

    #region GetAccountByNumber Tests

    [Fact]
    public async Task GetAccountByNumber_WhenAccountExists_ShouldTrimInputAndReturnAccountDto()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-EUR-2000000002", Currency.EUR);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByAccountNumberAsync("CBL-EUR-2000000002", cts.Token))
            .ReturnsAsync(account);

        var handler = new GetAccountByNumberQueryHandler(_accountRepositoryMock.Object);

        var result = await handler.Handle(new GetAccountByNumberQuery("  CBL-EUR-2000000002  "), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(account.Id);
        result.Value.AccountNumber.Should().Be("CBL-EUR-2000000002");
        result.Value.Currency.Should().Be(Currency.EUR);

        _accountRepositoryMock.Verify(r => r.GetByAccountNumberAsync("CBL-EUR-2000000002", cts.Token), Times.Once);
    }

    [Fact]
    public async Task GetAccountByNumber_WhenAccountDoesNotExist_ShouldReturnNotFoundWithTrimmedNumber()
    {
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByAccountNumberAsync("CBL-USD-MISSING", cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = new GetAccountByNumberQueryHandler(_accountRepositoryMock.Object);

        var result = await handler.Handle(new GetAccountByNumberQuery("  CBL-USD-MISSING  "), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain("CBL-USD-MISSING");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetAccountByNumberValidator_WhenNullEmptyOrWhitespace_ShouldFail(string? accountNumber)
    {
        var validator = new GetAccountByNumberQueryValidator();

        var result = validator.Validate(new GetAccountByNumberQuery(accountNumber!));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetAccountByNumberQuery.AccountNumber));
    }

    [Fact]
    public void GetAccountByNumberValidator_WhenTrimmedLengthIsAtBoundary_ShouldPassFor50AndFailFor51()
    {
        var validator = new GetAccountByNumberQueryValidator();

        var validPadded = "  " + new string('A', GetAccountByNumberQueryValidator.MaxAccountNumberLength) + "  ";
        var tooLong = new string('A', GetAccountByNumberQueryValidator.MaxAccountNumberLength + 1);

        validator.Validate(new GetAccountByNumberQuery(validPadded)).IsValid.Should().BeTrue();

        var failure = validator.Validate(new GetAccountByNumberQuery(tooLong));
        failure.IsValid.Should().BeFalse();
        failure.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetAccountByNumberQuery.AccountNumber));
    }

    #endregion

    #region GetUserAccounts Tests

    [Fact]
    public async Task GetUserAccounts_WhenUserHasAccounts_ShouldReturnMappedAccountDtos()
    {
        var userId = Guid.NewGuid();
        var usdAccount = Account.Create(userId, "CBL-USD-3000000001", Currency.USD);
        var gbpAccount = Account.Create(userId, "CBL-GBP-3000000002", Currency.GBP);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByUserIdAsync(userId, cts.Token))
            .ReturnsAsync(new[] { usdAccount, gbpAccount });

        var handler = new GetUserAccountsQueryHandler(_accountRepositoryMock.Object);

        var result = await handler.Handle(new GetUserAccountsQuery(userId), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);
        result.Value[0].Id.Should().Be(usdAccount.Id);
        result.Value[0].AccountNumber.Should().Be("CBL-USD-3000000001");
        result.Value[1].Id.Should().Be(gbpAccount.Id);
        result.Value[1].AccountNumber.Should().Be("CBL-GBP-3000000002");

        _accountRepositoryMock.Verify(r => r.GetByUserIdAsync(userId, cts.Token), Times.Once);
    }

    [Fact]
    public async Task GetUserAccounts_WhenUserHasNoAccounts_ShouldReturnSuccessWithEmptyList()
    {
        var userId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByUserIdAsync(userId, cts.Token))
            .ReturnsAsync(Array.Empty<Account>());

        var handler = new GetUserAccountsQueryHandler(_accountRepositoryMock.Object);

        var result = await handler.Handle(new GetUserAccountsQuery(userId), cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
        _accountRepositoryMock.Verify(r => r.GetByUserIdAsync(userId, cts.Token), Times.Once);
    }

    [Fact]
    public void GetUserAccountsValidator_WhenUserIdIsEmpty_ShouldFail()
    {
        var validator = new GetUserAccountsQueryValidator();

        var result = validator.Validate(new GetUserAccountsQuery(Guid.Empty));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetUserAccountsQuery.UserId));
    }

    [Fact]
    public void GetUserAccountsValidator_WhenUserIdIsValid_ShouldPass()
    {
        var validator = new GetUserAccountsQueryValidator();

        var result = validator.Validate(new GetUserAccountsQuery(Guid.NewGuid()));

        result.IsValid.Should().BeTrue();
    }

    #endregion

    #region MediatR Pipeline Tests

    [Fact]
    public async Task MediatRPipeline_WhenQueriesAreInvalid_ShouldShortCircuitWithoutCallingRepository()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => Mock.Of<IUnitOfWork>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var byIdResult = await sender.Send(new GetAccountByIdQuery(Guid.Empty));
        var byNumberResult = await sender.Send(new GetAccountByNumberQuery("   "));
        var byUserResult = await sender.Send(new GetUserAccountsQuery(Guid.Empty));

        byIdResult.IsFailure.Should().BeTrue();
        byIdResult.Error.Type.Should().Be(ErrorType.Validation);

        byNumberResult.IsFailure.Should().BeTrue();
        byNumberResult.Error.Type.Should().Be(ErrorType.Validation);

        byUserResult.IsFailure.Should().BeTrue();
        byUserResult.Error.Type.Should().Be(ErrorType.Validation);

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _accountRepositoryMock.Verify(r => r.GetByAccountNumberAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _accountRepositoryMock.Verify(r => r.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MediatRPipeline_WhenQueriesAreValid_ShouldInvokeHandlersAndReturnResults()
    {
        var userId = Guid.NewGuid();
        var account = Account.Create(userId, "CBL-USD-7777777777", Currency.USD);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);
        _accountRepositoryMock
            .Setup(r => r.GetByAccountNumberAsync("CBL-USD-7777777777", It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);
        _accountRepositoryMock
            .Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { account });

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => Mock.Of<IUnitOfWork>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var byIdResult = await sender.Send(new GetAccountByIdQuery(account.Id));
        var byNumberResult = await sender.Send(new GetAccountByNumberQuery("  CBL-USD-7777777777  "));
        var byUserResult = await sender.Send(new GetUserAccountsQuery(userId));

        byIdResult.IsSuccess.Should().BeTrue();
        byIdResult.Value.Id.Should().Be(account.Id);

        byNumberResult.IsSuccess.Should().BeTrue();
        byNumberResult.Value.Id.Should().Be(account.Id);

        byUserResult.IsSuccess.Should().BeTrue();
        byUserResult.Value.Should().ContainSingle(a => a.Id == account.Id);
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public async Task QueryHandlerConstructorsAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actById = () => new GetAccountByIdQueryHandler(null!);
        var actByNumber = () => new GetAccountByNumberQueryHandler(null!);
        var actByUser = () => new GetUserAccountsQueryHandler(null!);

        actById.Should().Throw<ArgumentNullException>();
        actByNumber.Should().Throw<ArgumentNullException>();
        actByUser.Should().Throw<ArgumentNullException>();

        var byIdHandler = new GetAccountByIdQueryHandler(_accountRepositoryMock.Object);
        var byNumberHandler = new GetAccountByNumberQueryHandler(_accountRepositoryMock.Object);
        var byUserHandler = new GetUserAccountsQueryHandler(_accountRepositoryMock.Object);

        await FluentActions.Awaiting(() => byIdHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => byNumberHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => byUserHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion
}
