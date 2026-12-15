using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CoreBankingLedger.API.Middleware;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Idempotency;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreBankingLedger.Integration.Tests.EndToEnd;

[Collection(PostgresApiTestFixture.CollectionName)]
public sealed class IdempotencyStoreEndToEndTests
{
    private readonly PostgresApiTestFixture _fixture;

    public IdempotencyStoreEndToEndTests(PostgresApiTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Replay_WithSemanticallyEquivalentReorderedJson_ShouldReturnCachedResponseWithReplayedHeaderAndNoDuplicatePosting()
    {
        using var client = _fixture.CreateClient();
        var account = await CreateAccountAsync(client, Currency.USD);
        var key = $"IDEMP-CANON-{Guid.NewGuid():N}";

        var firstBody = $$"""
            {
              "accountId": "{{account.Id}}",
              "amount": 250.00,
              "currency": "USD",
              "description": "Canonical JSON replay test",
              "metadata": {
                "channel": "wire",
                "batchId": 7
              }
            }
            """;

        // Same semantics: reordered top-level & nested keys, compact formatting, 250 vs 250.00.
        var equivalentSecondBody =
            $$"""{"metadata":{"batchId":7,"channel":"wire"},"description":"Canonical JSON replay test","currency":"USD","amount":250,"accountId":"{{account.Id}}"}""";

        var firstResponse = await PostRawJsonWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            firstBody);

        firstResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        firstResponse.Headers.Contains(IdempotencyMiddleware.IdempotencyReplayedHeaderName).Should().BeFalse();
        var firstResponseText = await firstResponse.Content.ReadAsStringAsync();
        var firstTx = Deserialize<TransactionDto>(firstResponseText);

        var replayResponse = await PostRawJsonWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            equivalentSecondBody);

        replayResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        replayResponse.Headers.TryGetValues(IdempotencyMiddleware.IdempotencyReplayedHeaderName, out var replayedHeader)
            .Should().BeTrue();
        replayedHeader.Should().ContainSingle().Which.Should().Be("true");

        var replayResponseText = await replayResponse.Content.ReadAsStringAsync();
        replayResponseText.Should().Be(firstResponseText);
        var replayedTx = Deserialize<TransactionDto>(replayResponseText);
        replayedTx.Id.Should().Be(firstTx.Id);

        (await GetAccountAsync(client, account.Id)).CurrentBalance.Should().Be(250.00m);

        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var txCount = await dbContext.Transactions.AsNoTracking().CountAsync(t => t.Reference == key);
        txCount.Should().Be(1);

        var record = await dbContext.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.Key == key);
        record.StatusCode.Should().Be((int)HttpStatusCode.Created);
        record.RequestPath.Should().Be("/api/v1/transactions/deposits");
        record.RequestHash.Trim().Should().HaveLength(64);
        record.ResponseBody.Should().Be(firstResponseText);
        record.ExpiresAtUtc.Should().BeAfter(record.CreatedAtUtc);
    }

    [Fact]
    public async Task PayloadMismatch_WhenAmountDescriptionOrAccountDiffers_ShouldReturn409PayloadMismatchAndPreserveOriginalRecord()
    {
        using var client = _fixture.CreateClient();
        var accountA = await CreateAccountAsync(client, Currency.USD);
        var accountB = await CreateAccountAsync(client, Currency.USD);
        var key = $"IDEMP-MISMATCH-{Guid.NewGuid():N}";

        var originalResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            new
            {
                accountId = accountA.Id,
                amount = 400.00m,
                currency = "USD",
                description = "Original deposit"
            });

        originalResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var originalBody = await originalResponse.Content.ReadAsStringAsync();

        string originalHash;
        await using (var inspectScope = _fixture.CreateScope())
        {
            var db = inspectScope.ServiceProvider.GetRequiredService<BankingDbContext>();
            originalHash = (await db.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.Key == key)).RequestHash;
        }

        // Variant 1: Different amount.
        var differentAmount = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            new
            {
                accountId = accountA.Id,
                amount = 401.00m,
                currency = "USD",
                description = "Original deposit"
            });
        await AssertProblemDetailsAsync(
            differentAmount,
            HttpStatusCode.Conflict,
            IdempotencyMiddleware.PayloadMismatchErrorCode,
            "/api/v1/transactions/deposits");

        // Variant 2: Different description.
        var differentDescription = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            new
            {
                accountId = accountA.Id,
                amount = 400.00m,
                currency = "USD",
                description = "Tampered description"
            });
        await AssertProblemDetailsAsync(
            differentDescription,
            HttpStatusCode.Conflict,
            IdempotencyMiddleware.PayloadMismatchErrorCode,
            "/api/v1/transactions/deposits");

        // Variant 3: Different account.
        var differentAccount = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            new
            {
                accountId = accountB.Id,
                amount = 400.00m,
                currency = "USD",
                description = "Original deposit"
            });
        await AssertProblemDetailsAsync(
            differentAccount,
            HttpStatusCode.Conflict,
            IdempotencyMiddleware.PayloadMismatchErrorCode,
            "/api/v1/transactions/deposits");

        // Original balances and original IdempotencyRecord remain completely untouched.
        (await GetAccountAsync(client, accountA.Id)).CurrentBalance.Should().Be(400.00m);
        (await GetAccountAsync(client, accountB.Id)).CurrentBalance.Should().Be(0.00m);

        await using var verifyScope = _fixture.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<BankingDbContext>();
        var persistedRecord = await verifyDb.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.Key == key);
        persistedRecord.RequestHash.Should().Be(originalHash);
        persistedRecord.StatusCode.Should().Be((int)HttpStatusCode.Created);
        persistedRecord.ResponseBody.Should().Be(originalBody);
    }

    [Fact]
    public async Task PayloadMismatch_WhenReusingDepositKeyOnWithdrawalsEndpoint_ShouldReturn409PayloadMismatch()
    {
        using var client = _fixture.CreateClient();
        var account = await CreateAccountAsync(client, Currency.USD);
        var key = $"IDEMP-CROSS-EP-{Guid.NewGuid():N}";

        var payload = new
        {
            accountId = account.Id,
            amount = 300.00m,
            currency = "USD",
            description = "Cross-endpoint test"
        };

        var depositResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            payload);
        depositResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // Identical JSON payload sent to a different endpoint with the same Idempotency-Key.
        var withdrawalResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/withdrawals",
            key,
            payload);

        await AssertProblemDetailsAsync(
            withdrawalResponse,
            HttpStatusCode.Conflict,
            IdempotencyMiddleware.PayloadMismatchErrorCode,
            "/api/v1/transactions/withdrawals");

        (await GetAccountAsync(client, account.Id)).CurrentBalance.Should().Be(300.00m);
    }

    [Fact]
    public async Task InFlightRecord_WhenConcurrentLeaderDoesNotCompleteWithinPollTimeout_ShouldReturn409RequestInProgress()
    {
        using var client = _fixture.CreateClient();
        var account = await CreateAccountAsync(client, Currency.USD);
        var key = $"IDEMP-INFLIGHT-{Guid.NewGuid():N}";

        var payloadJson = JsonSerializer.Serialize(
            new
            {
                accountId = account.Id,
                amount = 125.00m,
                currency = "USD",
                description = "Stuck in-flight simulation"
            },
            PostgresApiTestFixture.ApiJsonOptions);

        var matchingHash = IdempotencyMiddleware.ComputeRequestHash(
            HttpMethod.Post.Method,
            "/api/v1/transactions/deposits",
            payloadJson);

        var now = DateTime.UtcNow;
        await using (var seedScope = _fixture.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<BankingDbContext>();
            db.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Key = key,
                RequestPath = "/api/v1/transactions/deposits",
                RequestHash = matchingHash,
                StatusCode = null,
                ContentType = null,
                ResponseBody = null,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(1)
            });
            await db.SaveChangesAsync();
        }

        var response = await PostRawJsonWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            payloadJson);

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.Conflict,
            IdempotencyMiddleware.RequestInProgressErrorCode,
            "/api/v1/transactions/deposits");

        (await GetAccountAsync(client, account.Id)).CurrentBalance.Should().Be(0.00m);

        await using var verifyScope = _fixture.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<BankingDbContext>();
        var record = await verifyDb.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.Key == key);
        record.StatusCode.Should().BeNull();
    }

    [Fact]
    public async Task ExpiredRecord_ShouldBeCleanedUpAndAllowFreshAcquisition()
    {
        using var client = _fixture.CreateClient();
        var account = await CreateAccountAsync(client, Currency.USD);
        var key = $"IDEMP-EXPIRED-{Guid.NewGuid():N}";

        var staleHash = IdempotencyMiddleware.ComputeRequestHash(
            HttpMethod.Post.Method,
            "/api/v1/transactions/deposits",
            """{"stale":true}""");

        var now = DateTime.UtcNow;
        await using (var seedScope = _fixture.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<BankingDbContext>();
            db.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Key = key,
                RequestPath = "/api/v1/transactions/deposits",
                RequestHash = staleHash,
                StatusCode = (int)HttpStatusCode.Created,
                ContentType = "application/json; charset=utf-8",
                ResponseBody = """{"stale":true}""",
                CreatedAtUtc = now.AddHours(-25),
                ExpiresAtUtc = now.AddHours(-1)
            });
            await db.SaveChangesAsync();
        }

        var freshResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            key,
            new
            {
                accountId = account.Id,
                amount = 175.00m,
                currency = "USD",
                description = "Fresh post after expiry"
            });

        freshResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        freshResponse.Headers.Contains(IdempotencyMiddleware.IdempotencyReplayedHeaderName).Should().BeFalse();

        var createdTx = Deserialize<TransactionDto>(await freshResponse.Content.ReadAsStringAsync());
        createdTx.Reference.Should().Be(key);
        createdTx.Amount.Should().Be(175.00m);

        (await GetAccountAsync(client, account.Id)).CurrentBalance.Should().Be(175.00m);

        await using var verifyScope = _fixture.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<BankingDbContext>();
        var refreshedRecord = await verifyDb.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.Key == key);
        refreshedRecord.RequestHash.Should().NotBe(staleHash);
        refreshedRecord.ExpiresAtUtc.Should().BeAfter(DateTime.UtcNow);
        refreshedRecord.StatusCode.Should().Be((int)HttpStatusCode.Created);
    }

    [Fact]
    public async Task FailedRequest_WhenInsufficientFundsOrValidationError_ShouldReleaseKeyForCleanRetry()
    {
        using var client = _fixture.CreateClient();
        var account = await CreateAccountAsync(client, Currency.USD);

        // Case 1: 422 InsufficientFunds releases key so retry succeeds once funded.
        var withdrawalKey = $"IDEMP-REL-422-{Guid.NewGuid():N}";
        var withdrawalPayload = new
        {
            accountId = account.Id,
            amount = 100.00m,
            currency = "USD",
            description = "Retry after funding"
        };

        var failedWithdrawal = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/withdrawals",
            withdrawalKey,
            withdrawalPayload);

        await AssertProblemDetailsAsync(
            failedWithdrawal,
            HttpStatusCode.UnprocessableEntity,
            "Transaction.InsufficientFunds",
            "/api/v1/transactions/withdrawals");

        await using (var checkScope = _fixture.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<BankingDbContext>();
            var leftover = await db.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Key == withdrawalKey);
            leftover.Should().BeNull("a 422 business-rule failure must release its in-flight idempotency record");
        }

        // Fund the account, then retry with the exact same Idempotency-Key.
        var fundingResponse = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            $"FUND-{Guid.NewGuid():N}",
            new
            {
                accountId = account.Id,
                amount = 150.00m,
                currency = "USD",
                description = "Funding account"
            });
        fundingResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var retriedWithdrawal = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/withdrawals",
            withdrawalKey,
            withdrawalPayload);

        retriedWithdrawal.StatusCode.Should().Be(HttpStatusCode.Created);
        retriedWithdrawal.Headers.Contains(IdempotencyMiddleware.IdempotencyReplayedHeaderName).Should().BeFalse();
        (await GetAccountAsync(client, account.Id)).CurrentBalance.Should().Be(50.00m);

        // Case 2: 400 Validation failure releases key so corrected payload can reuse the same key.
        var validationKey = $"IDEMP-REL-400-{Guid.NewGuid():N}";
        var invalidDeposit = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            validationKey,
            new
            {
                accountId = account.Id,
                amount = -10.00m,
                currency = "USD",
                description = "Invalid negative deposit"
            });

        await AssertProblemDetailsAsync(
            invalidDeposit,
            HttpStatusCode.BadRequest,
            "Validation.Failed",
            "/api/v1/transactions/deposits");

        var fixedDeposit = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            validationKey,
            new
            {
                accountId = account.Id,
                amount = 25.00m,
                currency = "USD",
                description = "Fixed valid deposit"
            });

        fixedDeposit.StatusCode.Should().Be(HttpStatusCode.Created);
        (await GetAccountAsync(client, account.Id)).CurrentBalance.Should().Be(75.00m);
    }

    [Fact]
    public async Task OversizedIdempotencyKey_ShouldReturn400InvalidKeyProblemDetails()
    {
        using var client = _fixture.CreateClient();
        var account = await CreateAccountAsync(client, Currency.USD);
        var oversizedKey = new string('K', IdempotencyMiddleware.MaxIdempotencyKeyLength + 1);

        var response = await PostWithIdempotencyKeyAsync(
            client,
            "/api/v1/transactions/deposits",
            oversizedKey,
            new
            {
                accountId = account.Id,
                amount = 10.00m,
                currency = "USD",
                description = "Oversized key test"
            });

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.BadRequest,
            IdempotencyMiddleware.InvalidKeyErrorCode,
            "/api/v1/transactions/deposits");
    }

    [Fact]
    public async Task RawSqlInsert_InvalidIdempotencyRecords_ShouldEnforceAllPostgresCheckConstraints()
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();
        var validHash = new string('a', 64);

        // Empty Key violates CK_IdempotencyRecords_Key_NotEmpty.
        var emptyKeyAct = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "IdempotencyRecords" ("Key", "RequestPath", "RequestHash", "CreatedAtUtc", "ExpiresAtUtc")
            VALUES ('', '/api/v1/transactions/deposits', {0}, NOW(), NOW() + INTERVAL '1 hour');
            """,
            validHash);

        var emptyKeyEx = (await emptyKeyAct.Should().ThrowAsync<PostgresException>()).Which;
        emptyKeyEx.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        emptyKeyEx.ConstraintName.Should().Be("CK_IdempotencyRecords_Key_NotEmpty");

        // Empty RequestHash violates CK_IdempotencyRecords_RequestHash_NotEmpty.
        var emptyHashAct = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "IdempotencyRecords" ("Key", "RequestPath", "RequestHash", "CreatedAtUtc", "ExpiresAtUtc")
            VALUES ({0}, '/api/v1/transactions/deposits', '', NOW(), NOW() + INTERVAL '1 hour');
            """,
            $"CHK-HASH-{Guid.NewGuid():N}");

        var emptyHashEx = (await emptyHashAct.Should().ThrowAsync<PostgresException>()).Which;
        emptyHashEx.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        emptyHashEx.ConstraintName.Should().Be("CK_IdempotencyRecords_RequestHash_NotEmpty");

        // ExpiresAtUtc <= CreatedAtUtc violates CK_IdempotencyRecords_ExpiresAt_AfterCreatedAt.
        var invalidExpiryAct = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "IdempotencyRecords" ("Key", "RequestPath", "RequestHash", "CreatedAtUtc", "ExpiresAtUtc")
            VALUES ({0}, '/api/v1/transactions/deposits', {1}, NOW(), NOW() - INTERVAL '1 minute');
            """,
            $"CHK-EXP-{Guid.NewGuid():N}",
            validHash);

        var invalidExpiryEx = (await invalidExpiryAct.Should().ThrowAsync<PostgresException>()).Which;
        invalidExpiryEx.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        invalidExpiryEx.ConstraintName.Should().Be("CK_IdempotencyRecords_ExpiresAt_AfterCreatedAt");
    }

    [Fact]
    public void ComputeRequestHash_ShouldNormalizeJsonKeyOrderNumbersPathCasingAndFallbackForNonJsonOrEmptyBody()
    {
        var hashA = IdempotencyMiddleware.ComputeRequestHash(
            "POST",
            "/api/v1/transactions/deposits",
            """{ "b": 100.00, "a": { "y": 2, "x": 1 } }""");

        var hashB = IdempotencyMiddleware.ComputeRequestHash(
            "post",
            "/API/V1/Transactions/Deposits",
            """{"a":{"x":1,"y":2},"b":100}""");

        hashA.Should().HaveLength(64);
        hashA.Should().Be(hashB);

        var differentPathHash = IdempotencyMiddleware.ComputeRequestHash(
            "POST",
            "/api/v1/transactions/withdrawals",
            """{"a":{"x":1,"y":2},"b":100}""");
        differentPathHash.Should().NotBe(hashA);

        var emptyBodyHash1 = IdempotencyMiddleware.ComputeRequestHash("POST", "/api/v1/accounts/1/activate", string.Empty);
        var emptyBodyHash2 = IdempotencyMiddleware.ComputeRequestHash("POST", "/api/v1/accounts/1/activate", (string?)null);
        emptyBodyHash1.Should().HaveLength(64);
        emptyBodyHash1.Should().Be(emptyBodyHash2);

        var nonJsonHash1 = IdempotencyMiddleware.ComputeRequestHash("POST", "/api/v1/custom", "plain-text-payload");
        var nonJsonHash2 = IdempotencyMiddleware.ComputeRequestHash("POST", "/api/v1/custom", "plain-text-payload");
        var nonJsonHashDiff = IdempotencyMiddleware.ComputeRequestHash("POST", "/api/v1/custom", "other-text-payload");
        nonJsonHash1.Should().HaveLength(64);
        nonJsonHash1.Should().Be(nonJsonHash2);
        nonJsonHash1.Should().NotBe(nonJsonHashDiff);
    }

    private static async Task<AccountDto> CreateAccountAsync(HttpClient client, Currency currency)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/accounts",
            new { userId = Guid.NewGuid(), currency = currency.ToString() },
            PostgresApiTestFixture.ApiJsonOptions);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadAsStringAsync();
        return Deserialize<AccountDto>(body);
    }

    private static async Task<AccountDto> GetAccountAsync(HttpClient client, Guid accountId)
    {
        var response = await client.GetAsync($"/api/v1/accounts/{accountId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        return Deserialize<AccountDto>(body);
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
        request.Headers.Add(IdempotencyMiddleware.IdempotencyKeyHeaderName, idempotencyKey);

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostRawJsonWithIdempotencyKeyAsync(
        HttpClient client,
        string url,
        string idempotencyKey,
        string rawJson)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(rawJson, Encoding.UTF8, "application/json")
        };
        request.Headers.Add(IdempotencyMiddleware.IdempotencyKeyHeaderName, idempotencyKey);

        return await client.SendAsync(request);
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
