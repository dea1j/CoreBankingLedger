using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoreBankingLedger.API.Controllers;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace CoreBankingLedger.Integration.Tests.EndToEnd;

[Collection(PostgresApiTestFixture.CollectionName)]
public sealed class HighConcurrencyStressTests
{
    private readonly PostgresApiTestFixture _fixture;
    private readonly ITestOutputHelper _output;

    public HighConcurrencyStressTests(PostgresApiTestFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task DoubleSpendStorm_50RawConcurrentTransfers_ShouldPreventOverdraftAndPreserveLedgerParity()
    {
        using var client = _fixture.CreateClient();
        var accountA = await CreateAccountAsync(client, Currency.USD);
        var accountB = await CreateAccountAsync(client, Currency.USD);
        await DepositAsync(client, accountA.Id, 1000.00m, Currency.USD);

        const int workerCount = 50;
        const decimal transferAmount = 100.00m;
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, workerCount)
            .Select(async index =>
            {
                await startGate.Task;
                var key = $"STORM-RAW-{index:D2}-{Guid.NewGuid():N}";
                return await SendTransferAsync(client, accountA.Id, accountB.Id, transferAmount, Currency.USD, key);
            })
            .ToArray();

        startGate.SetResult();
        var results = await Task.WhenAll(tasks);

        var statusCounts = results
            .GroupBy(r => r.StatusCode)
            .ToDictionary(g => g.Key, g => g.Count());

        _output.WriteLine(
            "Raw 50-thread storm status counts: " +
            string.Join(", ", statusCounts.Select(kvp => $"{(int)kvp.Key}={kvp.Value}")));

        results.Should().NotContain(
            r => r.StatusCode == HttpStatusCode.InternalServerError,
            "zero 500 Internal Server Errors may occur under raw concurrency; bodies: " +
            string.Join(" | ", results.Where(r => r.StatusCode == HttpStatusCode.InternalServerError).Select(r => r.Body)));

        results.Should().OnlyContain(r =>
            r.StatusCode == HttpStatusCode.Created
            || r.StatusCode == HttpStatusCode.UnprocessableEntity
            || r.StatusCode == HttpStatusCode.Conflict);

        var successCount = results.Count(r => r.StatusCode == HttpStatusCode.Created);
        successCount.Should().BeInRange(1, 10, "at least one transfer must succeed and never more than 10 (zero double-spend)");

        var finalA = await GetAccountAsync(client, accountA.Id);
        var finalB = await GetAccountAsync(client, accountB.Id);

        finalA.CurrentBalance.Should().Be(1000.00m - (successCount * transferAmount));
        finalA.CurrentBalance.Should().BeGreaterOrEqualTo(0.00m);
        finalB.CurrentBalance.Should().Be(successCount * transferAmount);

        await AssertAccountLedgerParityAsync(accountA.Id, finalA.CurrentBalance);
        await AssertAccountLedgerParityAsync(accountB.Id, finalB.CurrentBalance);
    }

    [Fact]
    public async Task DoubleSpendExhaustion_50ConcurrentTransfersWithClientConflictRetry_ShouldSucceedExactly10AndReject40()
    {
        using var client = _fixture.CreateClient();
        var accountA = await CreateAccountAsync(client, Currency.USD);
        var accountB = await CreateAccountAsync(client, Currency.USD);
        await DepositAsync(client, accountA.Id, 1000.00m, Currency.USD);

        const int workerCount = 50;
        const decimal transferAmount = 100.00m;
        const int maxClientConflictRetries = 80;
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, workerCount)
            .Select(async index =>
            {
                await startGate.Task;
                var key = $"STORM-RETRY-{index:D2}-{Guid.NewGuid():N}";
                return await SendTransferWithConflictRetryAsync(
                    client,
                    accountA.Id,
                    accountB.Id,
                    transferAmount,
                    Currency.USD,
                    key,
                    maxClientConflictRetries);
            })
            .ToArray();

        startGate.SetResult();
        var results = await Task.WhenAll(tasks);

        var statusCounts = results
            .GroupBy(r => r.StatusCode)
            .ToDictionary(g => g.Key, g => g.Count());

        _output.WriteLine(
            "Retry 50-thread exhaustion status counts: " +
            string.Join(", ", statusCounts.Select(kvp => $"{(int)kvp.Key}={kvp.Value}")));

        results.Should().NotContain(
            r => r.StatusCode == HttpStatusCode.InternalServerError,
            "zero 500 Internal Server Errors may occur under retry storm; bodies: " +
            string.Join(" | ", results.Where(r => r.StatusCode == HttpStatusCode.InternalServerError).Select(r => r.Body)));

        var succeeded = results.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        var rejected = results.Where(r => r.StatusCode == HttpStatusCode.UnprocessableEntity).ToList();

        succeeded.Should().HaveCount(10, "exactly 10 transfers of $100 should drain $1,000.00");
        rejected.Should().HaveCount(40, "the remaining 40 transfers must fail cleanly with 422 InsufficientFunds");

        foreach (var failure in rejected)
        {
            failure.ContentType.Should().Be("application/problem+json");
            ExtractErrorCode(failure.Body).Should().Be("Transaction.InsufficientFunds");
        }

        var finalA = await GetAccountAsync(client, accountA.Id);
        var finalB = await GetAccountAsync(client, accountB.Id);

        finalA.CurrentBalance.Should().Be(0.00m);
        finalB.CurrentBalance.Should().Be(1000.00m);

        await AssertAccountLedgerParityAsync(accountA.Id, 0.00m);
        await AssertAccountLedgerParityAsync(accountB.Id, 1000.00m);
    }

    [Fact]
    public async Task OpposingTransfers_20x20SimultaneousBidirectionalStorm_ShouldHaveZeroDeadlocksAndConserveFunds()
    {
        using var client = _fixture.CreateClient();
        var accountA = await CreateAccountAsync(client, Currency.USD);
        var accountB = await CreateAccountAsync(client, Currency.USD);
        await DepositAsync(client, accountA.Id, 5000.00m, Currency.USD);
        await DepositAsync(client, accountB.Id, 5000.00m, Currency.USD);

        var deadlocksBefore = await GetPostgresDeadlockCountAsync();

        const int transfersPerDirection = 20;
        const decimal transferAmount = 50.00m;
        const int maxClientConflictRetries = 80;
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var aToBTasks = Enumerable.Range(0, transfersPerDirection)
            .Select(async index =>
            {
                await startGate.Task;
                var key = $"OPP-AB-{index:D2}-{Guid.NewGuid():N}";
                return await SendTransferWithConflictRetryAsync(
                    client,
                    accountA.Id,
                    accountB.Id,
                    transferAmount,
                    Currency.USD,
                    key,
                    maxClientConflictRetries);
            });

        var bToATasks = Enumerable.Range(0, transfersPerDirection)
            .Select(async index =>
            {
                await startGate.Task;
                var key = $"OPP-BA-{index:D2}-{Guid.NewGuid():N}";
                return await SendTransferWithConflictRetryAsync(
                    client,
                    accountB.Id,
                    accountA.Id,
                    transferAmount,
                    Currency.USD,
                    key,
                    maxClientConflictRetries);
            });

        var allTasks = aToBTasks.Concat(bToATasks).ToArray();
        startGate.SetResult();
        var results = await Task.WhenAll(allTasks);

        var deadlocksAfter = await GetPostgresDeadlockCountAsync();

        var statusCounts = results
            .GroupBy(r => r.StatusCode)
            .ToDictionary(g => g.Key, g => g.Count());

        _output.WriteLine(
            $"Opposing 20x20 storm status counts: {string.Join(", ", statusCounts.Select(kvp => $"{(int)kvp.Key}={kvp.Value}"))} | PG deadlocks delta: {deadlocksAfter - deadlocksBefore}");

        results.Should().NotContain(
            r => r.StatusCode == HttpStatusCode.InternalServerError,
            "zero 500 Internal Server Errors (including 40P01 deadlocks) may occur; bodies: " +
            string.Join(" | ", results.Where(r => r.StatusCode == HttpStatusCode.InternalServerError).Select(r => r.Body)));

        deadlocksAfter.Should().Be(deadlocksBefore, "ordered account loading/locking must produce zero PostgreSQL 40P01 deadlocks");
        results.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created);

        var finalA = await GetAccountAsync(client, accountA.Id);
        var finalB = await GetAccountAsync(client, accountB.Id);

        (finalA.CurrentBalance + finalB.CurrentBalance).Should().Be(10000.00m);
        finalA.CurrentBalance.Should().Be(5000.00m);
        finalB.CurrentBalance.Should().Be(5000.00m);

        await AssertAccountLedgerParityAsync(accountA.Id, finalA.CurrentBalance);
        await AssertAccountLedgerParityAsync(accountB.Id, finalB.CurrentBalance);
        await AssertGlobalCurrencyLedgerZeroSumAsync(Currency.USD);
    }

    [Fact]
    public async Task DuplicateIdempotencyKeyStorm_10ParallelIdenticalDeposits_ShouldPostExactlyOnce()
    {
        using var client = _fixture.CreateClient();
        var accountC = await CreateAccountAsync(client, Currency.USD);

        const int workerCount = 10;
        const decimal depositAmount = 250.00m;
        var sharedIdempotencyKey = $"IDEMP-STORM-{Guid.NewGuid():N}";
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, workerCount)
            .Select(async _ =>
            {
                await startGate.Task;
                return await SendDepositAsync(client, accountC.Id, depositAmount, Currency.USD, sharedIdempotencyKey);
            })
            .ToArray();

        startGate.SetResult();
        var results = await Task.WhenAll(tasks);

        var statusCounts = results
            .GroupBy(r => r.StatusCode)
            .ToDictionary(g => g.Key, g => g.Count());

        _output.WriteLine(
            "Duplicate idempotency 10-thread storm status counts: " +
            string.Join(", ", statusCounts.Select(kvp => $"{(int)kvp.Key}={kvp.Value}")));

        results.Should().NotContain(
            r => r.StatusCode == HttpStatusCode.InternalServerError,
            "zero 500 Internal Server Errors may occur; bodies: " +
            string.Join(" | ", results.Where(r => r.StatusCode == HttpStatusCode.InternalServerError).Select(r => r.Body)));

        results.Should().OnlyContain(r =>
            r.StatusCode == HttpStatusCode.Created
            || r.StatusCode == HttpStatusCode.Conflict);

        foreach (var conflict in results.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            conflict.ContentType.Should().Be("application/problem+json");
            ExtractErrorCode(conflict.Body).Should().Be("Transaction.ConcurrencyConflict");
        }

        var createdDtos = results
            .Where(r => r.StatusCode == HttpStatusCode.Created)
            .Select(r => JsonSerializer.Deserialize<TransactionDto>(r.Body, PostgresApiTestFixture.ApiJsonOptions)!)
            .ToList();

        createdDtos.Should().NotBeEmpty();
        var committedTransactionId = createdDtos.Select(t => t.Id).Distinct().Should().ContainSingle(
            "every successful response for the same Idempotency-Key must reference the exact same committed transaction").Subject;

        // A post-storm replay with the exact same Idempotency-Key must cleanly return the committed transaction.
        var postStormReplay = await SendDepositAsync(client, accountC.Id, depositAmount, Currency.USD, sharedIdempotencyKey);
        postStormReplay.StatusCode.Should().Be(HttpStatusCode.Created);
        var replayedDto = JsonSerializer.Deserialize<TransactionDto>(postStormReplay.Body, PostgresApiTestFixture.ApiJsonOptions)!;
        replayedDto.Id.Should().Be(committedTransactionId);

        var finalC = await GetAccountAsync(client, accountC.Id);
        finalC.CurrentBalance.Should().Be(depositAmount);

        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var persistedTxCount = await dbContext.Transactions
            .AsNoTracking()
            .CountAsync(t => t.Reference == sharedIdempotencyKey);

        persistedTxCount.Should().Be(1, "exactly one Transaction row must exist in PostgreSQL for the shared Idempotency-Key");

        await AssertAccountLedgerParityAsync(accountC.Id, depositAmount);
        await AssertGlobalCurrencyLedgerZeroSumAsync(Currency.USD);
    }

    private async Task<AccountDto> CreateAccountAsync(HttpClient client, Currency currency)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/accounts",
            new { userId = Guid.NewGuid(), currency = currency.ToString() },
            PostgresApiTestFixture.ApiJsonOptions);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<AccountDto>(body, PostgresApiTestFixture.ApiJsonOptions)!;
    }

    private async Task DepositAsync(HttpClient client, Guid accountId, decimal amount, Currency currency)
    {
        var key = $"FUND-{Guid.NewGuid():N}";
        var result = await SendDepositAsync(client, accountId, amount, currency, key);
        result.StatusCode.Should().Be(HttpStatusCode.Created, $"funding deposit failed: {result.Body}");
    }

    private static async Task<HttpCallResult> SendDepositAsync(
        HttpClient client,
        Guid accountId,
        decimal amount,
        Currency currency,
        string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/deposits")
        {
            Content = JsonContent.Create(
                new
                {
                    accountId,
                    amount,
                    currency = currency.ToString(),
                    description = "Stress test deposit"
                },
                options: PostgresApiTestFixture.ApiJsonOptions)
        };
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, idempotencyKey);

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return new HttpCallResult(response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
    }

    private static async Task<HttpCallResult> SendTransferAsync(
        HttpClient client,
        Guid sourceAccountId,
        Guid destinationAccountId,
        decimal amount,
        Currency currency,
        string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/transfers")
        {
            Content = JsonContent.Create(
                new
                {
                    sourceAccountId,
                    destinationAccountId,
                    amount,
                    currency = currency.ToString(),
                    description = "Stress test transfer"
                },
                options: PostgresApiTestFixture.ApiJsonOptions)
        };
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, idempotencyKey);

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return new HttpCallResult(response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
    }

    private static async Task<HttpCallResult> SendTransferWithConflictRetryAsync(
        HttpClient client,
        Guid sourceAccountId,
        Guid destinationAccountId,
        decimal amount,
        Currency currency,
        string idempotencyKey,
        int maxRetries)
    {
        for (var attempt = 0; ; attempt++)
        {
            var result = await SendTransferAsync(
                client,
                sourceAccountId,
                destinationAccountId,
                amount,
                currency,
                idempotencyKey);

            if (result.StatusCode != HttpStatusCode.Conflict || attempt >= maxRetries)
            {
                return result;
            }

            var delayMs = Random.Shared.Next(5, 35);
            await Task.Delay(delayMs);
        }
    }

    private static async Task<AccountDto> GetAccountAsync(HttpClient client, Guid accountId)
    {
        var response = await client.GetAsync($"/api/v1/accounts/{accountId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<AccountDto>(body, PostgresApiTestFixture.ApiJsonOptions)!;
    }

    private static string? ExtractErrorCode(string problemJson)
    {
        using var doc = JsonDocument.Parse(problemJson);
        return doc.RootElement.TryGetProperty("errorCode", out var prop) ? prop.GetString() : null;
    }

    private async Task AssertAccountLedgerParityAsync(Guid accountId, decimal expectedBalance)
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var persistedBalance = await dbContext.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => a.CurrentBalance)
            .SingleAsync();

        var ledgerSum = await dbContext.LedgerEntries
            .AsNoTracking()
            .Where(e => e.AccountId == accountId)
            .SumAsync(e => (decimal?)e.Amount) ?? 0.00m;

        persistedBalance.Should().Be(expectedBalance);
        ledgerSum.Should().Be(persistedBalance, $"SUM(LedgerEntries.Amount) for account {accountId} must equal CurrentBalance");
    }

    private async Task AssertGlobalCurrencyLedgerZeroSumAsync(Currency currency)
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var netCurrencySum = await dbContext.LedgerEntries
            .AsNoTracking()
            .Join(
                dbContext.Accounts.AsNoTracking().Where(a => a.Currency == currency),
                entry => entry.AccountId,
                account => account.Id,
                (entry, _) => entry.Amount)
            .SumAsync(amount => (decimal?)amount) ?? 0.00m;

        netCurrencySum.Should().Be(0.00m, $"global double-entry ledger sum for {currency} must be exactly zero");
    }

    private async Task<long> GetPostgresDeadlockCountAsync()
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database();";
        var scalar = await command.ExecuteScalarAsync();
        return Convert.ToInt64(scalar);
    }

    private sealed record HttpCallResult(HttpStatusCode StatusCode, string? ContentType, string Body);
}
