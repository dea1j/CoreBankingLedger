using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoreBankingLedger.API.Controllers;
using CoreBankingLedger.API.Middleware;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoreBankingLedger.Integration.Tests.EndToEnd;

[Collection(PostgresApiTestFixture.CollectionName)]
public sealed class BankingApiEndToEndTests
{
    private readonly PostgresApiTestFixture _fixture;

    public BankingApiEndToEndTests(PostgresApiTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task StartupMigrationAndSeeder_ShouldProvisionSchemaAndAllEightSystemAccounts()
    {
        _fixture.SeededSystemAccountCount.Should().Be(8);

        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var appliedMigrations = await dbContext.Database.GetAppliedMigrationsAsync();
        appliedMigrations.Should().Contain(m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        appliedMigrations.Should().Contain(m => m.EndsWith("_AddIdempotencyRecords", StringComparison.Ordinal));

        var systemAccounts = await dbContext.Accounts
            .AsNoTracking()
            .Where(a => a.Type != AccountType.Customer)
            .ToListAsync();

        systemAccounts.Should().HaveCount(8);
        systemAccounts.Where(a => a.Type == AccountType.SystemSettlement)
            .Should().HaveCount(4)
            .And.OnlyContain(a => a.AllowNegativeBalance && a.IsActive);
        systemAccounts.Where(a => a.Type == AccountType.FeeRevenue)
            .Should().HaveCount(4)
            .And.OnlyContain(a => !a.AllowNegativeBalance && a.IsActive);
    }

    [Fact]
    public async Task FullBankingLifecycle_ShouldEnforceDoubleEntryIdempotencyStatementsAndAccountLifecycle()
    {
        using var client = _fixture.CreateClient();
        var userId = Guid.NewGuid();

        // 1. Create Account A and Account B in USD.
        var (accountAResponse, accountAJson) = await PostJsonRawAsync(
            client,
            "/api/v1/accounts",
            new { userId, currency = "USD" });

        accountAResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var accountA = Deserialize<AccountDto>(accountAJson);
        accountAResponse.Headers.Location.Should().NotBeNull();
        accountAResponse.Headers.Location!.AbsolutePath.Should().Be($"/api/v1/accounts/{accountA.Id}");

        using (var doc = JsonDocument.Parse(accountAJson))
        {
            doc.RootElement.GetProperty("currency").GetString().Should().Be("USD");
            doc.RootElement.GetProperty("type").GetString().Should().Be("Customer");
        }

        accountA.UserId.Should().Be(userId);
        accountA.Currency.Should().Be(Currency.USD);
        accountA.Type.Should().Be(AccountType.Customer);
        accountA.CurrentBalance.Should().Be(0.00m);
        accountA.IsActive.Should().BeTrue();

        var (accountBResponse, accountBJson) = await PostJsonRawAsync(
            client,
            "/api/v1/accounts",
            new { userId, currency = "USD" });

        accountBResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var accountB = Deserialize<AccountDto>(accountBJson);
        accountBResponse.Headers.Location.Should().NotBeNull();
        accountBResponse.Headers.Location!.AbsolutePath.Should().Be($"/api/v1/accounts/{accountB.Id}");
        accountB.Currency.Should().Be(Currency.USD);
        accountB.CurrentBalance.Should().Be(0.00m);

        // Verify account lookup endpoints against real PostgreSQL.
        var byNumberResponse = await client.GetAsync($"/api/v1/accounts/by-number/{Uri.EscapeDataString(accountA.AccountNumber)}");
        byNumberResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetchedByNumber = await ReadJsonAsync<AccountDto>(byNumberResponse);
        fetchedByNumber.Id.Should().Be(accountA.Id);

        var byUserResponse = await client.GetAsync($"/api/v1/accounts/by-user/{userId}");
        byUserResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var userAccounts = await ReadJsonAsync<List<AccountDto>>(byUserResponse);
        userAccounts.Select(a => a.Id).Should().Contain([accountA.Id, accountB.Id]);

        // 2. Deposit $1,000.00 into Account A with Idempotency-Key header + JSON Metadata.
        var depositKey = $"DEP-E2E-{Guid.NewGuid():N}";
        var depositPayload = new
        {
            accountId = accountA.Id,
            amount = 1000.00m,
            currency = "USD",
            description = "Initial wire deposit",
            metadata = new
            {
                channel = "wire",
                originBank = "TEST-BANK-01",
                batchId = 42
            }
        };

        var depositResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            depositKey,
            depositPayload);

        depositResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        depositResponse.Headers.Location.Should().NotBeNull();
        depositResponse.Headers.Location!.AbsolutePath.Should().Be($"/api/v1/transactions/{depositKey}");

        var depositTx = await ReadJsonAsync<TransactionDto>(depositResponse);
        depositTx.Reference.Should().Be(depositKey);
        depositTx.Type.Should().Be(TransactionType.Deposit);
        depositTx.Amount.Should().Be(1000.00m);
        depositTx.Currency.Should().Be(Currency.USD);
        depositTx.Metadata.Should().NotBeNullOrWhiteSpace();
        using (var metadataDoc = JsonDocument.Parse(depositTx.Metadata!))
        {
            metadataDoc.RootElement.GetProperty("channel").GetString().Should().Be("wire");
            metadataDoc.RootElement.GetProperty("batchId").GetInt32().Should().Be(42);
        }

        depositTx.LedgerEntries.Should().HaveCount(2);
        depositTx.LedgerEntries.Sum(e => e.Amount).Should().Be(0.00m);
        depositTx.LedgerEntries.Should().OnlyContain(e => e.SequenceNumber > 0);

        var customerDepositLeg = depositTx.LedgerEntries.Single(e => e.AccountId == accountA.Id);
        customerDepositLeg.Amount.Should().Be(1000.00m);
        customerDepositLeg.BalanceAfter.Should().Be(1000.00m);

        // 3. Idempotency replay on real PostgreSQL: identical request returns identical Transaction.Id, balance stays $1,000.00.
        var replayResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            depositKey,
            depositPayload);

        replayResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        replayResponse.Headers.TryGetValues(IdempotencyMiddleware.IdempotencyReplayedHeaderName, out var replayedValues)
            .Should().BeTrue();
        replayedValues.Should().ContainSingle().Which.Should().Be("true");
        var replayedTx = await ReadJsonAsync<TransactionDto>(replayResponse);
        replayedTx.Id.Should().Be(depositTx.Id);
        replayedTx.Reference.Should().Be(depositTx.Reference);

        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(1000.00m);

        // 4. Idempotency conflict on real PostgreSQL:
        //    (a) same Idempotency-Key header with different payload -> 409 Idempotency.PayloadMismatch from IdempotencyMiddleware.
        var conflictResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            depositKey,
            new
            {
                accountId = accountA.Id,
                amount = 750.00m,
                currency = "USD",
                description = "Conflicting replay"
            });

        await AssertProblemDetailsAsync(
            conflictResponse,
            HttpStatusCode.Conflict,
            IdempotencyMiddleware.PayloadMismatchErrorCode,
            "/api/v1/transactions/deposits");

        //    (b) body-only Reference mismatch without Idempotency-Key header -> 409 Transaction.IdempotencyConflict from Application handler.
        var bodyReferenceConflictResponse = await client.PostAsJsonAsync(
            "/api/v1/transactions/deposits",
            new
            {
                accountId = accountA.Id,
                amount = 750.00m,
                currency = "USD",
                reference = depositKey,
                description = "Conflicting body reference replay"
            },
            PostgresApiTestFixture.ApiJsonOptions);

        await AssertProblemDetailsAsync(
            bodyReferenceConflictResponse,
            HttpStatusCode.Conflict,
            "Transaction.IdempotencyConflict",
            "/api/v1/transactions/deposits");

        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(1000.00m);

        // 5. Transfer $350.00 from Account A -> Account B.
        var transferKey = $"XFR-E2E-{Guid.NewGuid():N}";
        var transferResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/transfers",
            transferKey,
            new
            {
                sourceAccountId = accountA.Id,
                destinationAccountId = accountB.Id,
                amount = 350.00m,
                currency = "USD",
                description = "Invoice settlement"
            });

        transferResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var transferTx = await ReadJsonAsync<TransactionDto>(transferResponse);
        transferTx.Type.Should().Be(TransactionType.Transfer);
        transferTx.LedgerEntries.Should().HaveCount(2);
        transferTx.LedgerEntries.Sum(e => e.Amount).Should().Be(0.00m);
        transferTx.LedgerEntries.Single(e => e.AccountId == accountA.Id).BalanceAfter.Should().Be(650.00m);
        transferTx.LedgerEntries.Single(e => e.AccountId == accountB.Id).BalanceAfter.Should().Be(350.00m);

        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(650.00m);
        (await GetAccountAsync(client, accountB.Id)).CurrentBalance.Should().Be(350.00m);

        // 6. Withdraw $150.00 from Account A -> balance $500.00; attempt $600.00 over-withdrawal -> 422 InsufficientFunds.
        var withdrawKey = $"WDR-E2E-{Guid.NewGuid():N}";
        var withdrawResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/withdrawals",
            withdrawKey,
            new
            {
                accountId = accountA.Id,
                amount = 150.00m,
                currency = "USD",
                description = "ATM cash withdrawal"
            });

        withdrawResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var withdrawTx = await ReadJsonAsync<TransactionDto>(withdrawResponse);
        withdrawTx.Type.Should().Be(TransactionType.Withdrawal);
        withdrawTx.LedgerEntries.Should().HaveCount(2);
        withdrawTx.LedgerEntries.Sum(e => e.Amount).Should().Be(0.00m);
        withdrawTx.LedgerEntries.Single(e => e.AccountId == accountA.Id).BalanceAfter.Should().Be(500.00m);

        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(500.00m);

        var overWithdrawResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/withdrawals",
            $"WDR-OVER-{Guid.NewGuid():N}",
            new
            {
                accountId = accountA.Id,
                amount = 600.00m,
                currency = "USD",
                description = "Overdraft attempt"
            });

        await AssertProblemDetailsAsync(
            overWithdrawResponse,
            HttpStatusCode.UnprocessableEntity,
            "Transaction.InsufficientFunds",
            "/api/v1/transactions/withdrawals");

        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(500.00m);

        // 7. Statement query + real PostgreSQL IDENTITY SequenceNumber cursor pagination.
        var fullStatementResponse = await client.GetAsync($"/api/v1/accounts/{accountA.Id}/statement");
        fullStatementResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fullStatement = await ReadJsonAsync<AccountStatementDto>(fullStatementResponse);

        fullStatement.AccountId.Should().Be(accountA.Id);
        fullStatement.Currency.Should().Be(Currency.USD);
        fullStatement.OpeningBalance.Should().Be(0.00m);
        fullStatement.ClosingBalance.Should().Be(500.00m);
        fullStatement.CurrentBalance.Should().Be(500.00m);
        fullStatement.NextSequenceNumber.Should().BeNull();
        fullStatement.Entries.Should().HaveCount(3);
        fullStatement.Entries.Select(e => e.Amount).Should().ContainInOrder(1000.00m, -350.00m, -150.00m);
        fullStatement.Entries.Select(e => e.BalanceAfter).Should().ContainInOrder(1000.00m, 650.00m, 500.00m);
        fullStatement.Entries.Should().OnlyContain(e => e.SequenceNumber > 0);
        fullStatement.Entries[1].SequenceNumber.Should().BeGreaterThan(fullStatement.Entries[0].SequenceNumber);
        fullStatement.Entries[2].SequenceNumber.Should().BeGreaterThan(fullStatement.Entries[1].SequenceNumber);

        var page1Response = await client.GetAsync($"/api/v1/accounts/{accountA.Id}/statement?pageSize=2");
        page1Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page1 = await ReadJsonAsync<AccountStatementDto>(page1Response);
        page1.Entries.Should().HaveCount(2);
        page1.OpeningBalance.Should().Be(0.00m);
        page1.ClosingBalance.Should().Be(650.00m);
        page1.CurrentBalance.Should().Be(500.00m);
        page1.NextSequenceNumber.Should().Be(page1.Entries[^1].SequenceNumber);

        var page2Response = await client.GetAsync(
            $"/api/v1/accounts/{accountA.Id}/statement?afterSequenceNumber={page1.NextSequenceNumber}&pageSize=2");
        page2Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page2 = await ReadJsonAsync<AccountStatementDto>(page2Response);
        page2.Entries.Should().ContainSingle();
        page2.Entries[0].SequenceNumber.Should().Be(fullStatement.Entries[2].SequenceNumber);
        page2.Entries[0].SequenceNumber.Should().BeGreaterThan(page1.Entries[^1].SequenceNumber);
        page2.OpeningBalance.Should().Be(650.00m);
        page2.ClosingBalance.Should().Be(500.00m);
        page2.CurrentBalance.Should().Be(500.00m);
        page2.NextSequenceNumber.Should().BeNull();

        // 8. Transaction lookup endpoints by reference and by ID.
        var txByRefResponse = await client.GetAsync($"/api/v1/transactions/{Uri.EscapeDataString(depositKey)}");
        txByRefResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var txByRef = await ReadJsonAsync<TransactionDto>(txByRefResponse);
        txByRef.Id.Should().Be(depositTx.Id);
        txByRef.Reference.Should().Be(depositKey);
        txByRef.LedgerEntries.Should().HaveCount(2);
        txByRef.LedgerEntries.Sum(e => e.Amount).Should().Be(0.00m);

        var txByIdResponse = await client.GetAsync($"/api/v1/transactions/by-id/{transferTx.Id}");
        txByIdResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var txById = await ReadJsonAsync<TransactionDto>(txByIdResponse);
        txById.Id.Should().Be(transferTx.Id);
        txById.Reference.Should().Be(transferKey);
        txById.LedgerEntries.Should().HaveCount(2);
        txById.LedgerEntries.Sum(e => e.Amount).Should().Be(0.00m);

        // 9. Account deactivation & activation lifecycle rules.
        var deactivateWithBalanceResponse = await client.PostAsync($"/api/v1/accounts/{accountA.Id}/deactivate", null);
        await AssertProblemDetailsAsync(
            deactivateWithBalanceResponse,
            HttpStatusCode.UnprocessableEntity,
            "Account.NonZeroBalance",
            $"/api/v1/accounts/{accountA.Id}/deactivate");

        var drainResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/withdrawals",
            $"WDR-DRAIN-{Guid.NewGuid():N}",
            new
            {
                accountId = accountA.Id,
                amount = 500.00m,
                currency = "USD",
                description = "Drain before account deactivation"
            });
        drainResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(0.00m);

        var deactivateZeroResponse = await client.PostAsync($"/api/v1/accounts/{accountA.Id}/deactivate", null);
        deactivateZeroResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var deactivatedAccount = await ReadJsonAsync<AccountDto>(deactivateZeroResponse);
        deactivatedAccount.IsActive.Should().BeFalse();

        var depositToInactiveResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            $"DEP-INACT-{Guid.NewGuid():N}",
            new
            {
                accountId = accountA.Id,
                amount = 25.00m,
                currency = "USD",
                description = "Attempt on inactive account"
            });
        await AssertProblemDetailsAsync(
            depositToInactiveResponse,
            HttpStatusCode.UnprocessableEntity,
            "Transaction.AccountInactive",
            "/api/v1/transactions/deposits");

        var reactivateResponse = await client.PostAsync($"/api/v1/accounts/{accountA.Id}/activate", null);
        reactivateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var reactivatedAccount = await ReadJsonAsync<AccountDto>(reactivateResponse);
        reactivatedAccount.IsActive.Should().BeTrue();

        // 10. Global PostgreSQL double-entry ledger integrity & balance parity verification.
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var currencyLedgerSums = await dbContext.LedgerEntries
            .AsNoTracking()
            .Join(
                dbContext.Accounts.AsNoTracking(),
                entry => entry.AccountId,
                account => account.Id,
                (entry, account) => new { account.Currency, entry.Amount })
            .GroupBy(x => x.Currency)
            .Select(g => new { Currency = g.Key, NetSum = g.Sum(x => x.Amount) })
            .ToListAsync();

        currencyLedgerSums.Should().NotBeEmpty();
        currencyLedgerSums.Should().OnlyContain(x => x.NetSum == 0.00m);

        var usdSettlementId = await dbContext.Accounts
            .AsNoTracking()
            .Where(a => a.Type == AccountType.SystemSettlement && a.Currency == Currency.USD)
            .Select(a => a.Id)
            .SingleAsync();

        Guid[] verifiedAccountIds = [accountA.Id, accountB.Id, usdSettlementId];
        foreach (var accountId in verifiedAccountIds)
        {
            var persistedBalance = await dbContext.Accounts
                .AsNoTracking()
                .Where(a => a.Id == accountId)
                .Select(a => a.CurrentBalance)
                .SingleAsync();

            var ledgerSum = await dbContext.LedgerEntries
                .AsNoTracking()
                .Where(e => e.AccountId == accountId)
                .SumAsync(e => (decimal?)e.Amount) ?? 0.00m;

            persistedBalance.Should().Be(ledgerSum, $"account {accountId} balance must exactly match SUM(LedgerEntries.Amount)");
        }
    }

    private static async Task<(HttpResponseMessage Response, string Body)> PostJsonRawAsync(
        HttpClient client,
        string url,
        object payload)
    {
        var response = await client.PostAsJsonAsync(url, payload, PostgresApiTestFixture.ApiJsonOptions);
        var body = await response.Content.ReadAsStringAsync();
        return (response, body);
    }

    private static async Task<HttpResponseMessage> PostWithIdempotencyKeyAsync(
        HttpClient client,
        string url,
        string idempotencyKey,
        object payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload, options: PostgresApiTestFixture.ApiJsonOptions)
        };
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, idempotencyKey);

        return await client.SendAsync(request);
    }

    private static async Task<AccountDto> GetAccountAsync(HttpClient client, Guid accountId)
    {
        var response = await client.GetAsync($"/api/v1/accounts/{accountId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await ReadJsonAsync<AccountDto>(response);
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotBeNullOrWhiteSpace();
        return Deserialize<T>(body);
    }

    private static T Deserialize<T>(string json)
    {
        var result = JsonSerializer.Deserialize<T>(json, PostgresApiTestFixture.ApiJsonOptions);
        result.Should().NotBeNull();
        return result!;
    }

    private static async Task AssertProblemDetailsAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedErrorCode,
        string expectedInstance)
    {
        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotBeNullOrWhiteSpace();

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        root.GetProperty("status").GetInt32().Should().Be((int)expectedStatus);
        root.GetProperty("errorCode").GetString().Should().Be(expectedErrorCode);
        root.GetProperty("instance").GetString().Should().Be(expectedInstance);
        root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
    }
}
