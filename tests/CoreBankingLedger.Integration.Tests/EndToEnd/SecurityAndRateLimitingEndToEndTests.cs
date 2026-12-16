using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CoreBankingLedger.API.Observability;
using CoreBankingLedger.API.Security;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CoreBankingLedger.Integration.Tests.EndToEnd;

[Collection(PostgresApiTestFixture.CollectionName)]
public sealed class SecurityAndRateLimitingEndToEndTests
{
    private readonly PostgresApiTestFixture _fixture;

    public SecurityAndRateLimitingEndToEndTests(PostgresApiTestFixture fixture)
    {
        _fixture = fixture;
    }

    #region Authentication (401 Unauthorized)

    [Fact]
    public async Task ProtectedEndpoints_WithoutBearerToken_ShouldReturn401Rfc7807ProblemDetails()
    {
        using var anonymousClient = _fixture.CreateAnonymousClient();

        var createAccountResponse = await anonymousClient.PostAsJsonAsync("/api/v1/accounts", new
        {
            userId = Guid.NewGuid(),
            currency = "USD"
        });

        await AssertProblemDetailsAsync(
            createAccountResponse,
            HttpStatusCode.Unauthorized,
            SecurityExtensions.UnauthorizedErrorCode,
            "/api/v1/accounts");
        createAccountResponse.Headers.WwwAuthenticate.Should().NotBeEmpty();

        var getAccountResponse = await anonymousClient.GetAsync($"/api/v1/accounts/{Guid.NewGuid()}");
        await AssertProblemDetailsAsync(
            getAccountResponse,
            HttpStatusCode.Unauthorized,
            SecurityExtensions.UnauthorizedErrorCode);

        var depositResponse = await anonymousClient.PostAsJsonAsync("/api/v1/transactions/deposits", new
        {
            accountId = Guid.NewGuid(),
            amount = 50.00m,
            currency = "USD",
            reference = $"UNAUTH-DEP-{Guid.NewGuid():N}"
        });

        await AssertProblemDetailsAsync(
            depositResponse,
            HttpStatusCode.Unauthorized,
            SecurityExtensions.UnauthorizedErrorCode,
            "/api/v1/transactions/deposits");
    }

    [Fact]
    public async Task ProtectedEndpoints_WithExpiredTamperedOrWrongAudienceJwt_ShouldReturn401()
    {
        var expiredToken = _fixture.TokenGenerator.CreateToken(
            "expired-actor",
            [LedgerScopes.Read, LedgerScopes.Write],
            lifetime: TimeSpan.FromMinutes(-5));

        using (var expiredClient = _fixture.CreateClientWithToken(expiredToken))
        {
            var response = await expiredClient.GetAsync($"/api/v1/accounts/{Guid.NewGuid()}");
            await AssertProblemDetailsAsync(
                response,
                HttpStatusCode.Unauthorized,
                SecurityExtensions.UnauthorizedErrorCode);
        }

        var wrongSigningKey = TestJwtTokenGenerator.GenerateSigningKey();
        var wrongSignatureToken = _fixture.TokenGenerator.CreateToken(
            "tampered-actor",
            [LedgerScopes.Admin],
            signingKeyOverride: wrongSigningKey);

        using (var wrongSigClient = _fixture.CreateClientWithToken(wrongSignatureToken))
        {
            var response = await wrongSigClient.PostAsJsonAsync("/api/v1/accounts", new
            {
                userId = Guid.NewGuid(),
                currency = "USD"
            });

            await AssertProblemDetailsAsync(
                response,
                HttpStatusCode.Unauthorized,
                SecurityExtensions.UnauthorizedErrorCode);
        }

        var wrongAudienceToken = _fixture.TokenGenerator.CreateToken(
            "wrong-aud-actor",
            [LedgerScopes.Admin],
            audienceOverride: "OtherService.API");

        using (var wrongAudClient = _fixture.CreateClientWithToken(wrongAudienceToken))
        {
            var response = await wrongAudClient.GetAsync($"/api/v1/accounts/{Guid.NewGuid()}");
            await AssertProblemDetailsAsync(
                response,
                HttpStatusCode.Unauthorized,
                SecurityExtensions.UnauthorizedErrorCode);
        }
    }

    [Fact]
    public async Task UnconfiguredJwtSettings_ShouldFailClosedWith401WhileKeepingHealthEndpointsOpen()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.UseSetting("ConnectionStrings:DefaultConnection", _fixture.ConnectionString);
                builder.UseSetting("Authentication:Jwt:SigningKey", string.Empty);
                builder.UseSetting("Authentication:Jwt:Authority", string.Empty);
            });

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var liveResponse = await client.GetAsync(ObservabilityExtensions.LivenessEndpointPath);
        liveResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var anonResponse = await client.GetAsync($"/api/v1/accounts/{Guid.NewGuid()}");
        await AssertProblemDetailsAsync(
            anonResponse,
            HttpStatusCode.Unauthorized,
            SecurityExtensions.UnauthorizedErrorCode);

        var arbitraryToken = new TestJwtTokenGenerator().CreateFullAccessToken("untrusted-actor");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/accounts/{Guid.NewGuid()}");
        request.Headers.Authorization =
            new AuthenticationHeaderValue(JwtBearerDefaults.AuthenticationScheme, arbitraryToken);

        var forgedResponse = await client.SendAsync(request);
        await AssertProblemDetailsAsync(
            forgedResponse,
            HttpStatusCode.Unauthorized,
            SecurityExtensions.UnauthorizedErrorCode);
    }

    [Fact]
    public void SigningKeyShorterThan32Bytes_ShouldFailFastAtStartup()
    {
        var shortKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)); // 16 UTF-8 bytes (< 32)

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.UseSetting("Authentication:Jwt:SigningKey", shortKey);
            });

        var act = () => _ = factory.Services;

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*at least 32 UTF-8 bytes*");
    }

    #endregion

    #region Scope & Role Authorization (403 Forbidden / 200 / 201)

    [Fact]
    public async Task ScopePolicies_ShouldEnforceReadWriteAndAdminHierarchy()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient("scope-admin", LedgerScopes.Admin);
        using var readClient = _fixture.CreateAuthenticatedClient("scope-reader", LedgerScopes.Read);
        using var writeClient = _fixture.CreateAuthenticatedClient("scope-writer", LedgerScopes.Write);

        // Seed two accounts and one deposit using write scope.
        var accountA = await CreateAccountAsync(writeClient, Currency.USD);
        var accountB = await CreateAccountAsync(writeClient, Currency.USD);

        var depositRef = $"SCOPE-DEP-{Guid.NewGuid():N}";
        var depositResponse = await writeClient.PostAsJsonAsync("/api/v1/transactions/deposits", new
        {
            accountId = accountA.Id,
            amount = 500.00m,
            currency = "USD",
            reference = depositRef
        });
        depositResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var transferRef = $"SCOPE-TRF-{Guid.NewGuid():N}";
        var transferResponse = await writeClient.PostAsJsonAsync("/api/v1/transactions/transfers", new
        {
            sourceAccountId = accountA.Id,
            destinationAccountId = accountB.Id,
            amount = 100.00m,
            currency = "USD",
            reference = transferRef
        });
        transferResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // 1. ledger:read succeeds on GET endpoints and fails with 403 on write/admin endpoints.
        (await readClient.GetAsync($"/api/v1/accounts/{accountA.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await readClient.GetAsync($"/api/v1/transactions/{depositRef}")).StatusCode.Should().Be(HttpStatusCode.OK);

        await AssertProblemDetailsAsync(
            await readClient.PostAsJsonAsync("/api/v1/accounts", new { userId = Guid.NewGuid(), currency = "USD" }),
            HttpStatusCode.Forbidden,
            SecurityExtensions.ForbiddenErrorCode,
            "/api/v1/accounts");

        await AssertProblemDetailsAsync(
            await readClient.PostAsJsonAsync("/api/v1/transactions/deposits", new
            {
                accountId = accountA.Id,
                amount = 10.00m,
                currency = "USD",
                reference = $"READ-FORBIDDEN-{Guid.NewGuid():N}"
            }),
            HttpStatusCode.Forbidden,
            SecurityExtensions.ForbiddenErrorCode,
            "/api/v1/transactions/deposits");

        await AssertProblemDetailsAsync(
            await readClient.PostAsync($"/api/v1/accounts/{accountA.Id}/deactivate", content: null),
            HttpStatusCode.Forbidden,
            SecurityExtensions.ForbiddenErrorCode);

        // 2. ledger:write alone fails with 403 on GET endpoints and on admin lifecycle endpoints.
        await AssertProblemDetailsAsync(
            await writeClient.GetAsync($"/api/v1/accounts/{accountA.Id}"),
            HttpStatusCode.Forbidden,
            SecurityExtensions.ForbiddenErrorCode);

        await AssertProblemDetailsAsync(
            await writeClient.PostAsync($"/api/v1/accounts/{accountA.Id}/deactivate", content: null),
            HttpStatusCode.Forbidden,
            SecurityExtensions.ForbiddenErrorCode);

        await AssertProblemDetailsAsync(
            await writeClient.PostAsync($"/api/v1/accounts/{accountA.Id}/activate", content: null),
            HttpStatusCode.Forbidden,
            SecurityExtensions.ForbiddenErrorCode);

        // 3. ledger:admin succeeds across read, write, and admin lifecycle endpoints.
        var emptyAccount = await CreateAccountAsync(adminClient, Currency.USD);
        (await adminClient.GetAsync($"/api/v1/accounts/{emptyAccount.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await adminClient.PostAsync($"/api/v1/accounts/{emptyAccount.Id}/deactivate", content: null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await adminClient.PostAsync($"/api/v1/accounts/{emptyAccount.Id}/activate", content: null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. Repeated scp claims and Admin role claim are also honored.
        var scpToken = _fixture.TokenGenerator.CreateToken(
            "scp-actor",
            [LedgerScopes.Read, LedgerScopes.Write],
            emitScopeAsSeparateClaims: true);

        using (var scpClient = _fixture.CreateClientWithToken(scpToken))
        {
            (await scpClient.GetAsync($"/api/v1/accounts/{accountA.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
            var created = await CreateAccountAsync(scpClient, Currency.EUR);
            created.Currency.Should().Be(Currency.EUR);
        }

        var adminRoleToken = _fixture.TokenGenerator.CreateToken(
            "role-admin-actor",
            Array.Empty<string>(),
            extraClaims: [new Claim(ClaimTypes.Role, LedgerScopes.AdminRole)]);

        using (var adminRoleClient = _fixture.CreateClientWithToken(adminRoleToken))
        {
            var roleAccount = await CreateAccountAsync(adminRoleClient, Currency.GBP);
            (await adminRoleClient.PostAsync($"/api/v1/accounts/{roleAccount.Id}/deactivate", content: null))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task HealthEndpoints_WithoutAuthorizationToken_ShouldRemainAccessibleAndHealthy()
    {
        using var anonymousClient = _fixture.CreateAnonymousClient();

        var liveResponse = await anonymousClient.GetAsync(ObservabilityExtensions.LivenessEndpointPath);
        liveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var liveDoc = JsonDocument.Parse(await liveResponse.Content.ReadAsStringAsync()))
        {
            liveDoc.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        }

        var readyResponse = await anonymousClient.GetAsync(ObservabilityExtensions.ReadinessEndpointPath);
        readyResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var readyDoc = JsonDocument.Parse(await readyResponse.Content.ReadAsStringAsync()))
        {
            readyDoc.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        }
    }

    #endregion

    #region Audit Actor & Correlation Context on Live PostgreSQL 16

    [Fact]
    public async Task Transactions_WithJwtSubjectAndCorrelationHeader_ShouldPersistActorIdAndCorrelationIdInPostgreSql()
    {
        const string expectedActorId = "audit-actor-42";
        const string expectedCorrelationId = "corr-audit-001";

        using var actorClient = _fixture.CreateAuthenticatedClient(
            expectedActorId,
            LedgerScopes.Read,
            LedgerScopes.Write);

        var sourceAccount = await CreateAccountAsync(actorClient, Currency.USD);
        var destinationAccount = await CreateAccountAsync(actorClient, Currency.USD);

        var depositRef = $"AUDIT-DEP-{Guid.NewGuid():N}";
        var transferRef = $"AUDIT-TRF-{Guid.NewGuid():N}";
        var withdrawalRef = $"AUDIT-WDR-{Guid.NewGuid():N}";

        var depositDto = await PostTransactionWithCorrelationAsync(
            actorClient,
            "/api/v1/transactions/deposits",
            new
            {
                accountId = sourceAccount.Id,
                amount = 400.00m,
                currency = "USD",
                reference = depositRef,
                description = "Audited deposit"
            },
            expectedCorrelationId);

        var transferDto = await PostTransactionWithCorrelationAsync(
            actorClient,
            "/api/v1/transactions/transfers",
            new
            {
                sourceAccountId = sourceAccount.Id,
                destinationAccountId = destinationAccount.Id,
                amount = 150.00m,
                currency = "USD",
                reference = transferRef,
                description = "Audited transfer"
            },
            expectedCorrelationId);

        var withdrawalDto = await PostTransactionWithCorrelationAsync(
            actorClient,
            "/api/v1/transactions/withdrawals",
            new
            {
                accountId = destinationAccount.Id,
                amount = 50.00m,
                currency = "USD",
                reference = withdrawalRef,
                description = "Audited withdrawal"
            },
            expectedCorrelationId);

        foreach (var dto in new[] { depositDto, transferDto, withdrawalDto })
        {
            dto.ActorId.Should().Be(expectedActorId);
            dto.CorrelationId.Should().Be(expectedCorrelationId);
        }

        // Verify GET query returns persisted audit fields.
        var getByRefResponse = await actorClient.GetAsync($"/api/v1/transactions/{transferRef}");
        getByRefResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetchedTransfer = await getByRefResponse.Content.ReadFromJsonAsync<TransactionDto>(
            PostgresApiTestFixture.ApiJsonOptions);
        fetchedTransfer.Should().NotBeNull();
        fetchedTransfer!.ActorId.Should().Be(expectedActorId);
        fetchedTransfer.CorrelationId.Should().Be(expectedCorrelationId);

        // Verify live PostgreSQL Transactions table rows directly.
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var references = new[] { depositRef, transferRef, withdrawalRef };
        var persistedRows = await dbContext.Transactions
            .AsNoTracking()
            .Where(t => references.Contains(t.Reference))
            .ToListAsync();

        persistedRows.Should().HaveCount(3);
        persistedRows.Should().OnlyContain(t =>
            t.ActorId == expectedActorId
            && t.CorrelationId == expectedCorrelationId);
    }

    #endregion

    #region Rate Limiting (429 Too Many Requests + Per-Actor Partitioning)

    [Fact]
    public async Task WriteRateLimiting_ShouldReturn429WithRetryAfterPerActorWithoutBlockingOtherActorsOrReads()
    {
        var tokenGenerator = new TestJwtTokenGenerator();

        using var rateLimitedFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.UseSetting("ConnectionStrings:DefaultConnection", _fixture.ConnectionString);
                builder.UseSetting("Authentication:Jwt:Issuer", tokenGenerator.Issuer);
                builder.UseSetting("Authentication:Jwt:Audience", tokenGenerator.Audience);
                builder.UseSetting("Authentication:Jwt:SigningKey", tokenGenerator.SigningKey);
                builder.UseSetting("RateLimiting:Enabled", "true");
                builder.UseSetting("RateLimiting:PermitLimit", "3");
                builder.UseSetting("RateLimiting:WindowSeconds", "60");
                builder.UseSetting("RateLimiting:QueueLimit", "0");
                builder.ConfigureLogging(logging =>
                {
                    logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
                    logging.AddFilter("Microsoft.AspNetCore.HttpsPolicy.HttpsRedirectionMiddleware", LogLevel.Error);
                });
            });

        using var actorOneClient = CreateFactoryClient(
            rateLimitedFactory,
            tokenGenerator.CreateToken("rate-limit-actor-1", [LedgerScopes.Read, LedgerScopes.Write]));

        using var actorTwoClient = CreateFactoryClient(
            rateLimitedFactory,
            tokenGenerator.CreateToken("rate-limit-actor-2", [LedgerScopes.Read, LedgerScopes.Write]));

        AccountDto? lastCreatedAccount = null;

        // First 3 write requests for actor 1 succeed (201 Created).
        for (var i = 0; i < 3; i++)
        {
            lastCreatedAccount = await CreateAccountAsync(actorOneClient, Currency.USD);
        }

        // 4th write request for actor 1 is rejected with 429 Too Many Requests + Retry-After header.
        var throttledResponse = await actorOneClient.PostAsJsonAsync("/api/v1/accounts", new
        {
            userId = Guid.NewGuid(),
            currency = "USD"
        });

        await AssertProblemDetailsAsync(
            throttledResponse,
            HttpStatusCode.TooManyRequests,
            SecurityExtensions.RateLimitExceededErrorCode,
            "/api/v1/accounts");

        throttledResponse.Headers.TryGetValues("Retry-After", out var retryAfterValues).Should().BeTrue();
        var retryAfterRaw = retryAfterValues!.Single();
        int.TryParse(retryAfterRaw, out var retryAfterSeconds).Should().BeTrue();
        retryAfterSeconds.Should().BeGreaterThan(0);

        // A different actor has an independent partition and is NOT blocked.
        var actorTwoAccount = await CreateAccountAsync(actorTwoClient, Currency.USD);
        actorTwoAccount.Id.Should().NotBe(Guid.Empty);

        // GET read endpoints for the throttled actor remain unaffected.
        var readResponse = await actorOneClient.GetAsync($"/api/v1/accounts/{lastCreatedAccount!.Id}");
        readResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WriteRateLimiting_WhenDisabled_ShouldAllowRequestsBeyondPermitLimit()
    {
        var tokenGenerator = new TestJwtTokenGenerator();

        using var disabledFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.UseSetting("ConnectionStrings:DefaultConnection", _fixture.ConnectionString);
                builder.UseSetting("Authentication:Jwt:Issuer", tokenGenerator.Issuer);
                builder.UseSetting("Authentication:Jwt:Audience", tokenGenerator.Audience);
                builder.UseSetting("Authentication:Jwt:SigningKey", tokenGenerator.SigningKey);
                builder.UseSetting("RateLimiting:Enabled", "false");
                builder.UseSetting("RateLimiting:PermitLimit", "1");
                builder.UseSetting("RateLimiting:WindowSeconds", "60");
            });

        using var client = CreateFactoryClient(
            disabledFactory,
            tokenGenerator.CreateToken("rate-limit-disabled-actor", [LedgerScopes.Write]));

        var first = await CreateAccountAsync(client, Currency.USD);
        var second = await CreateAccountAsync(client, Currency.USD);

        first.Id.Should().NotBe(second.Id);
    }

    #endregion

    #region HttpAuditContextAccessor Direct Unit Tests

    [Fact]
    public void HttpAuditContextAccessor_ShouldResolveClaimsInPriorityOrderBoundTo128CharsAndFallbackCorrelationId()
    {
        var accessor = new HttpContextAccessor();
        var auditAccessor = new HttpAuditContextAccessor(accessor);

        // Null HttpContext -> null ActorId.
        auditAccessor.ActorId.Should().BeNull();

        // Unauthenticated user -> null ActorId even if claims exist.
        var unauthenticatedContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "spoofed")])),
            TraceIdentifier = "trace-unauth-001"
        };
        accessor.HttpContext = unauthenticatedContext;
        auditAccessor.ActorId.Should().BeNull();
        auditAccessor.CorrelationId.Should().Be("trace-unauth-001");

        // client_id fallback when sub/NameIdentifier absent + oversized value bounded to 128 chars.
        var oversizedClientId = new string('c', 160);
        var clientContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("client_id", $"  {oversizedClientId}  ")],
                authenticationType: "Bearer")),
            TraceIdentifier = "trace-client-001"
        };
        clientContext.Items[CorrelationIdMiddleware.HeaderName] = "  corr-explicit-123  ";
        accessor.HttpContext = clientContext;

        auditAccessor.ActorId.Should().HaveLength(HttpAuditContextAccessor.MaxAuditValueLength);
        auditAccessor.ActorId.Should().Be(new string('c', 128));
        auditAccessor.CorrelationId.Should().Be("corr-explicit-123");

        // azp fallback when sub/NameIdentifier/client_id absent.
        var azpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("azp", "partner-gateway")],
                authenticationType: "Bearer"))
        };
        accessor.HttpContext = azpContext;
        auditAccessor.ActorId.Should().Be("partner-gateway");
    }

    #endregion

    #region Helpers

    private static HttpClient CreateFactoryClient(WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(JwtBearerDefaults.AuthenticationScheme, token);
        return client;
    }

    private static async Task<AccountDto> CreateAccountAsync(HttpClient client, Currency currency)
    {
        var response = await client.PostAsJsonAsync("/api/v1/accounts", new
        {
            userId = Guid.NewGuid(),
            currency = currency.ToString()
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await response.Content.ReadFromJsonAsync<AccountDto>(PostgresApiTestFixture.ApiJsonOptions);
        dto.Should().NotBeNull();
        return dto!;
    }

    private static async Task<TransactionDto> PostTransactionWithCorrelationAsync(
        HttpClient client,
        string path,
        object payload,
        string correlationId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, correlationId);

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var dto = await response.Content.ReadFromJsonAsync<TransactionDto>(PostgresApiTestFixture.ApiJsonOptions);
        dto.Should().NotBeNull();
        return dto!;
    }

    private static async Task AssertProblemDetailsAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedErrorCode,
        string? expectedInstance = null)
    {
        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotBeNullOrWhiteSpace();

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        root.GetProperty("status").GetInt32().Should().Be((int)expectedStatus);
        root.GetProperty("errorCode").GetString().Should().Be(expectedErrorCode);
        root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();

        if (expectedInstance is not null)
        {
            root.GetProperty("instance").GetString().Should().Be(expectedInstance);
        }
    }

    #endregion
}
