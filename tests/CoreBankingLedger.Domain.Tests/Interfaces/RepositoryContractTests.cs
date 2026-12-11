using System.Reflection;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;
using Moq;

namespace CoreBankingLedger.Domain.Tests.Interfaces;

public class RepositoryContractTests
{
    private readonly NullabilityInfoContext _nullabilityContext = new();

    [Theory]
    [InlineData(typeof(IAccountRepository))]
    [InlineData(typeof(ITransactionRepository))]
    [InlineData(typeof(ILedgerEntryRepository))]
    [InlineData(typeof(IUnitOfWork))]
    public void DomainInterfaces_ShouldLiveInDomainInterfacesNamespace(Type interfaceType)
    {
        interfaceType.IsInterface.Should().BeTrue();
        interfaceType.Namespace.Should().Be("CoreBankingLedger.Domain.Interfaces");
    }

    [Fact]
    public void AllPublicInterfacesInDomainAssembly_ShouldLiveInDomainInterfacesNamespace()
    {
        var domainInterfaces = typeof(IAccountRepository).Assembly
            .GetExportedTypes()
            .Where(t => t.IsInterface)
            .ToList();

        domainInterfaces.Should().Contain(
        [
            typeof(IAccountRepository),
            typeof(ITransactionRepository),
            typeof(ILedgerEntryRepository),
            typeof(IUnitOfWork)
        ]);
        domainInterfaces.Should().OnlyContain(t => t.Namespace == "CoreBankingLedger.Domain.Interfaces");
    }

    [Fact]
    public void IAccountRepository_ShouldExposeExpectedContractSignatures()
    {
        var type = typeof(IAccountRepository);

        var getById = GetRequiredMethod(type, nameof(IAccountRepository.GetByIdAsync));
        AssertTaskReturnType(getById, typeof(Account), NullabilityState.Nullable);
        AssertParameters(getById,
            ("id", typeof(Guid), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var getByAccountNumber = GetRequiredMethod(type, nameof(IAccountRepository.GetByAccountNumberAsync));
        AssertTaskReturnType(getByAccountNumber, typeof(Account), NullabilityState.Nullable);
        AssertParameters(getByAccountNumber,
            ("accountNumber", typeof(string), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var getByUserId = GetRequiredMethod(type, nameof(IAccountRepository.GetByUserIdAsync));
        AssertTaskReturnType(getByUserId, typeof(IReadOnlyList<Account>), NullabilityState.NotNull);
        AssertParameters(getByUserId,
            ("userId", typeof(Guid), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var getByIdsOrdered = GetRequiredMethod(type, nameof(IAccountRepository.GetByIdsOrderedAsync));
        AssertTaskReturnType(getByIdsOrdered, typeof(IReadOnlyList<Account>), NullabilityState.NotNull);
        AssertParameters(getByIdsOrdered,
            ("ids", typeof(IEnumerable<Guid>), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var getSystemAccount = GetRequiredMethod(type, nameof(IAccountRepository.GetSystemAccountAsync));
        AssertTaskReturnType(getSystemAccount, typeof(Account), NullabilityState.Nullable);
        AssertParameters(getSystemAccount,
            ("accountType", typeof(AccountType), false, null),
            ("currency", typeof(Currency), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var existsByAccountNumber = GetRequiredMethod(type, nameof(IAccountRepository.ExistsByAccountNumberAsync));
        AssertTaskReturnType(existsByAccountNumber, typeof(bool), NullabilityState.NotNull);
        AssertParameters(existsByAccountNumber,
            ("accountNumber", typeof(string), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var add = GetRequiredMethod(type, nameof(IAccountRepository.Add));
        add.ReturnType.Should().Be(typeof(void));
        AssertParameters(add, ("account", typeof(Account), false, null));

        var update = GetRequiredMethod(type, nameof(IAccountRepository.Update));
        update.ReturnType.Should().Be(typeof(void));
        AssertParameters(update, ("account", typeof(Account), false, null));
    }

    [Fact]
    public void ITransactionRepository_ShouldExposeExpectedContractSignatures()
    {
        var type = typeof(ITransactionRepository);

        var add = GetRequiredMethod(type, nameof(ITransactionRepository.Add));
        add.ReturnType.Should().Be(typeof(void));
        AssertParameters(add, ("transaction", typeof(Transaction), false, null));

        var getById = GetRequiredMethod(type, nameof(ITransactionRepository.GetByIdAsync));
        AssertTaskReturnType(getById, typeof(Transaction), NullabilityState.Nullable);
        AssertParameters(getById,
            ("id", typeof(Guid), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var getByReference = GetRequiredMethod(type, nameof(ITransactionRepository.GetByReferenceAsync));
        AssertTaskReturnType(getByReference, typeof(Transaction), NullabilityState.Nullable);
        AssertParameters(getByReference,
            ("reference", typeof(string), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));
    }

    [Fact]
    public void ILedgerEntryRepository_ShouldExposeExpectedContractSignatures()
    {
        var type = typeof(ILedgerEntryRepository);

        var getByTransactionId = GetRequiredMethod(type, nameof(ILedgerEntryRepository.GetByTransactionIdAsync));
        AssertTaskReturnType(getByTransactionId, typeof(IReadOnlyList<LedgerEntry>), NullabilityState.NotNull);
        AssertParameters(getByTransactionId,
            ("transactionId", typeof(Guid), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var getByAccountId = GetRequiredMethod(type, nameof(ILedgerEntryRepository.GetByAccountIdAsync));
        AssertTaskReturnType(getByAccountId, typeof(IReadOnlyList<LedgerEntry>), NullabilityState.NotNull);
        AssertParameters(getByAccountId,
            ("accountId", typeof(Guid), false, null),
            ("fromUtc", typeof(DateTime?), true, null),
            ("toUtc", typeof(DateTime?), true, null),
            ("afterSequenceNumber", typeof(long?), true, null),
            ("pageSize", typeof(int), true, 50),
            ("cancellationToken", typeof(CancellationToken), true, null));
    }

    [Fact]
    public void IUnitOfWork_ShouldExposeExpectedContractSignatures()
    {
        var type = typeof(IUnitOfWork);

        var saveChanges = GetRequiredMethod(type, nameof(IUnitOfWork.SaveChangesAsync));
        AssertTaskReturnType(saveChanges, typeof(int), NullabilityState.NotNull);
        AssertParameters(saveChanges, ("cancellationToken", typeof(CancellationToken), true, null));

        var beginTx = GetRequiredMethod(type, nameof(IUnitOfWork.BeginTransactionAsync));
        beginTx.ReturnType.Should().Be(typeof(Task));
        AssertParameters(beginTx, ("cancellationToken", typeof(CancellationToken), true, null));

        var commitTx = GetRequiredMethod(type, nameof(IUnitOfWork.CommitTransactionAsync));
        commitTx.ReturnType.Should().Be(typeof(Task));
        AssertParameters(commitTx, ("cancellationToken", typeof(CancellationToken), true, null));

        var rollbackTx = GetRequiredMethod(type, nameof(IUnitOfWork.RollbackTransactionAsync));
        rollbackTx.ReturnType.Should().Be(typeof(Task));
        AssertParameters(rollbackTx, ("cancellationToken", typeof(CancellationToken), true, null));

        var executeMethods = type.GetMethods()
            .Where(m => m.Name == nameof(IUnitOfWork.ExecuteInTransactionAsync))
            .ToList();
        executeMethods.Should().HaveCount(2);

        var nonGenericExecute = executeMethods.Single(m => !m.IsGenericMethodDefinition);
        nonGenericExecute.ReturnType.Should().Be(typeof(Task));
        AssertParameters(nonGenericExecute,
            ("operation", typeof(Func<CancellationToken, Task>), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));

        var genericExecute = executeMethods.Single(m => m.IsGenericMethodDefinition);
        var genericArgs = genericExecute.GetGenericArguments();
        genericArgs.Should().HaveCount(1);
        var tResult = genericArgs[0];
        genericExecute.ReturnType.Should().Be(typeof(Task<>).MakeGenericType(tResult));
        AssertParameters(genericExecute,
            ("operation", typeof(Func<,>).MakeGenericType(typeof(CancellationToken), typeof(Task<>).MakeGenericType(tResult)), false, null),
            ("cancellationToken", typeof(CancellationToken), true, null));
    }

    [Fact]
    public async Task IAccountRepository_MockSmokeTest_SupportsNullableLookupsAndMutations()
    {
        var mock = new Mock<IAccountRepository>();
        var userId = Guid.NewGuid();
        var account = Account.Create(userId, "ACC-10001", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        mock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Account?)null);
        mock.Setup(r => r.GetByAccountNumberAsync("MISSING", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Account?)null);
        mock.Setup(r => r.GetByAccountNumberAsync(account.AccountNumber, It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);
        mock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Account> { account });
        mock.Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Account> { account, settlementAccount }.OrderBy(a => a.Id).ToList());
        mock.Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settlementAccount);
        mock.Setup(r => r.GetSystemAccountAsync(AccountType.FeeRevenue, Currency.EUR, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Account?)null);
        mock.Setup(r => r.ExistsByAccountNumberAsync(account.AccountNumber, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var repository = mock.Object;

        (await repository.GetByIdAsync(Guid.NewGuid())).Should().BeNull();
        (await repository.GetByAccountNumberAsync("MISSING")).Should().BeNull();
        (await repository.GetByAccountNumberAsync(account.AccountNumber)).Should().BeSameAs(account);
        (await repository.GetByUserIdAsync(userId)).Should().ContainSingle().Which.Should().BeSameAs(account);
        (await repository.GetByIdsOrderedAsync([settlementAccount.Id, account.Id])).Should().HaveCount(2)
            .And.BeInAscendingOrder(a => a.Id);
        (await repository.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD)).Should().BeSameAs(settlementAccount);
        (await repository.GetSystemAccountAsync(AccountType.FeeRevenue, Currency.EUR)).Should().BeNull();
        (await repository.ExistsByAccountNumberAsync(account.AccountNumber)).Should().BeTrue();

        repository.Add(account);
        repository.Update(account);

        mock.Verify(r => r.Add(account), Times.Once);
        mock.Verify(r => r.Update(account), Times.Once);
    }

    [Fact]
    public async Task ITransactionRepository_MockSmokeTest_SupportsAddAndNullableLookups()
    {
        var mock = new Mock<ITransactionRepository>();
        var transaction = Transaction.CreateDeposit("TX-REF-001", 250.00m, Currency.USD);

        mock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);
        mock.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(transaction);
        mock.Setup(r => r.GetByReferenceAsync("UNKNOWN", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);
        mock.Setup(r => r.GetByReferenceAsync(transaction.Reference, It.IsAny<CancellationToken>()))
            .ReturnsAsync(transaction);

        var repository = mock.Object;

        repository.Add(transaction);
        (await repository.GetByIdAsync(Guid.NewGuid())).Should().BeNull();
        (await repository.GetByIdAsync(transaction.Id)).Should().BeSameAs(transaction);
        (await repository.GetByReferenceAsync("UNKNOWN")).Should().BeNull();
        (await repository.GetByReferenceAsync(transaction.Reference)).Should().BeSameAs(transaction);

        mock.Verify(r => r.Add(transaction), Times.Once);
    }

    [Fact]
    public async Task ILedgerEntryRepository_MockSmokeTest_SupportsTransactionAndStatementQueries()
    {
        var mock = new Mock<ILedgerEntryRepository>();
        var account = Account.Create(Guid.NewGuid(), "ACC-20001", Currency.EUR);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-EUR", Currency.EUR, AccountType.SystemSettlement);
        var transaction = LedgerPostingService.PostDeposit("TX-REF-002", account, settlementAccount, 100.00m);
        var transactionEntries = transaction.LedgerEntries.ToList();
        var accountEntries = account.LedgerEntries.ToList();

        mock.Setup(r => r.GetByTransactionIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(transactionEntries);
        mock.Setup(r => r.GetByAccountIdAsync(
                account.Id,
                It.IsAny<DateTime?>(),
                It.IsAny<DateTime?>(),
                It.IsAny<long?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(accountEntries);

        var repository = mock.Object;

        var byTransaction = await repository.GetByTransactionIdAsync(transaction.Id);
        var defaultStatement = await repository.GetByAccountIdAsync(account.Id);
        var filteredStatement = await repository.GetByAccountIdAsync(
            account.Id,
            fromUtc: DateTime.UtcNow.AddDays(-7),
            toUtc: DateTime.UtcNow,
            afterSequenceNumber: 10L,
            pageSize: 25);

        byTransaction.Should().HaveCount(2);
        defaultStatement.Should().HaveCount(1);
        filteredStatement.Should().HaveCount(1);

        mock.Verify(r => r.GetByAccountIdAsync(account.Id, null, null, null, 50, It.IsAny<CancellationToken>()), Times.Once);
        mock.Verify(r => r.GetByAccountIdAsync(account.Id, It.IsNotNull<DateTime?>(), It.IsNotNull<DateTime?>(), 10L, 25, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IUnitOfWork_MockSmokeTest_SupportsExplicitAndScopedTransactions()
    {
        var mock = new Mock<IUnitOfWork>();

        mock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(2);
        mock.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mock.Setup(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mock.Setup(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mock.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task>, CancellationToken>((op, ct) => op(ct));
        mock.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task<string>>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<string>>, CancellationToken>((op, ct) => op(ct));

        var unitOfWork = mock.Object;

        await unitOfWork.BeginTransactionAsync();
        (await unitOfWork.SaveChangesAsync()).Should().Be(2);
        await unitOfWork.CommitTransactionAsync();
        await unitOfWork.RollbackTransactionAsync();

        var executed = false;
        await unitOfWork.ExecuteInTransactionAsync(_ =>
        {
            executed = true;
            return Task.CompletedTask;
        });
        executed.Should().BeTrue();

        var result = await unitOfWork.ExecuteInTransactionAsync(_ => Task.FromResult("committed"));
        result.Should().Be("committed");

        mock.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        mock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        mock.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        mock.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static MethodInfo GetRequiredMethod(Type type, string methodName)
    {
        var method = type.GetMethod(methodName);
        method.Should().NotBeNull($"expected method '{methodName}' on '{type.Name}'");
        return method!;
    }

    private void AssertTaskReturnType(MethodInfo method, Type expectedInnerType, NullabilityState expectedInnerNullability)
    {
        method.ReturnType.Should().Be(typeof(Task<>).MakeGenericType(expectedInnerType));

        var returnNullability = _nullabilityContext.Create(method.ReturnParameter);
        returnNullability.ReadState.Should().Be(NullabilityState.NotNull);
        returnNullability.GenericTypeArguments.Should().HaveCount(1);
        returnNullability.GenericTypeArguments[0].ReadState.Should().Be(expectedInnerNullability);
    }

    private static void AssertParameters(
        MethodInfo method,
        params (string Name, Type Type, bool IsOptional, object? DefaultValue)[] expected)
    {
        var parameters = method.GetParameters();
        parameters.Should().HaveCount(expected.Length);

        for (var i = 0; i < expected.Length; i++)
        {
            var actual = parameters[i];
            var exp = expected[i];

            actual.Name.Should().Be(exp.Name);
            actual.ParameterType.Should().Be(exp.Type);
            actual.IsOptional.Should().Be(exp.IsOptional);

            if (exp.IsOptional)
            {
                actual.HasDefaultValue.Should().BeTrue();
                actual.DefaultValue.Should().Be(exp.DefaultValue);
            }
        }
    }
}
