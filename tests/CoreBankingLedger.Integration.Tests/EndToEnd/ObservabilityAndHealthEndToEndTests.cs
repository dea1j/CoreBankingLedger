using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoreBankingLedger.API.Controllers;
using CoreBankingLedger.API.Health;
using CoreBankingLedger.API.Observability;
using CoreBankingLedger.Application.Common.Telemetry;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace CoreBankingLedger.Integration.Tests.EndToEnd;

[Collection(PostgresApiTestFixture.CollectionName)]
public sealed class ObservabilityAndHealthEndToEndTests
{
    private readonly PostgresApiTestFixture _fixture;

    public ObservabilityAndHealthEndToEndTests(PostgresApiTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task HealthLive_WithConfiguredDatabase_ShouldReturn200HealthyJsonWithCorrelationId()
    {
        using var client = _fixture.CreateClient();

        var response = await client.GetAsync(ObservabilityExtensions.LivenessEndpointPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        response.Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out var correlationValues).Should().BeTrue();
        correlationValues!.Single().Should().NotBeNullOrWhiteSpace();

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        root.GetProperty("status").GetString().Should().Be("Healthy");
        root.GetProperty("totalDurationMs").GetDouble().Should().BeGreaterOrEqualTo(0d);
        root.GetProperty("checks").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task HealthReady_WithLivePostgreSqlContainer_ShouldReturn200HealthyWithPostgresCheck()
    {
        using var client = _fixture.CreateClient();

        var response = await client.GetAsync(ObservabilityExtensions.ReadinessEndpointPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        root.GetProperty("status").GetString().Should().Be("Healthy");
        root.GetProperty("totalDurationMs").GetDouble().Should().BeGreaterOrEqualTo(0d);

        var checks = root.GetProperty("checks").EnumerateArray().ToList();
        checks.Should().ContainSingle();
        checks[0].GetProperty("name").GetString().Should().Be(PostgresReadinessHealthCheck.CheckName);
        checks[0].GetProperty("status").GetString().Should().Be("Healthy");
        checks[0].GetProperty("description").GetString().Should().Be("PostgreSQL database is reachable.");
        checks[0].GetProperty("durationMs").GetDouble().Should().BeGreaterOrEqualTo(0d);
    }

    [Fact]
    public async Task HealthEndpoints_WhenDatabaseIsUnconfigured_ShouldKeepLive200AndReturnReady503WithoutLeakingSecrets()
    {
        using var factory = new UnconfiguredDatabaseFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var liveResponse = await client.GetAsync(ObservabilityExtensions.LivenessEndpointPath);
        liveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var liveDoc = JsonDocument.Parse(await liveResponse.Content.ReadAsStringAsync()))
        {
            liveDoc.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        }

        var readyResponse = await client.GetAsync(ObservabilityExtensions.ReadinessEndpointPath);
        readyResponse.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        readyResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/json");

        var readyBody = await readyResponse.Content.ReadAsStringAsync();
        readyBody.Should().NotContain("StackTrace");
        readyBody.Should().NotContain("Npgsql");
        readyBody.Should().NotContain("Host=");
        readyBody.Should().NotContain("Password=");

        using var readyDoc = JsonDocument.Parse(readyBody);
        var root = readyDoc.RootElement;
        root.GetProperty("status").GetString().Should().Be("Unhealthy");

        var checks = root.GetProperty("checks").EnumerateArray().ToList();
        checks.Should().ContainSingle();
        checks[0].GetProperty("name").GetString().Should().Be(PostgresReadinessHealthCheck.CheckName);
        checks[0].GetProperty("status").GetString().Should().Be("Unhealthy");
        checks[0].GetProperty("description").GetString().Should().Be("Database is not configured.");
    }

    [Fact]
    public async Task CorrelationIdHeader_ShouldPropagateValidHeaderAutoGenerateWhenMissingAndRejectOversizedHeader()
    {
        using var client = _fixture.CreateClient();

        // 1. Explicit valid X-Correlation-Id is echoed back verbatim.
        using (var request = new HttpRequestMessage(HttpMethod.Get, ObservabilityExtensions.LivenessEndpointPath))
        {
            request.Headers.Add(CorrelationIdMiddleware.HeaderName, "e2e-corr-id-98765");
            var response = await client.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Headers.GetValues(CorrelationIdMiddleware.HeaderName)
                .Should().ContainSingle().Which.Should().Be("e2e-corr-id-98765");
        }

        // 2. Missing X-Correlation-Id generates a non-empty response header.
        using (var response = await client.GetAsync($"/api/v1/accounts/{Guid.NewGuid()}"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            response.Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out var values).Should().BeTrue();
            values!.Single().Should().NotBeNullOrWhiteSpace();
        }

        // 3. Oversized X-Correlation-Id is rejected and replaced with a safe value.
        var oversized = new string('x', CorrelationIdMiddleware.MaxLength + 10);
        using (var request = new HttpRequestMessage(HttpMethod.Get, ObservabilityExtensions.LivenessEndpointPath))
        {
            request.Headers.Add(CorrelationIdMiddleware.HeaderName, oversized);
            var response = await client.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var echoed = response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
            echoed.Should().NotBe(oversized);
            echoed.Length.Should().BeLessOrEqualTo(CorrelationIdMiddleware.MaxLength);
        }
    }

    [Fact]
    public async Task LiveDepositAndTransfer_ShouldEmitLedgerTransactionCountAndTransferDurationMetricsEndToEnd()
    {
        var recordedLongs = new ConcurrentQueue<(string Name, long Value, Dictionary<string, string?> Tags)>();
        var recordedDoubles = new ConcurrentQueue<(string Name, double Value, Dictionary<string, string?> Tags)>();

        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == LedgerMetrics.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };

        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            var dict = new Dictionary<string, string?>(tags.Length, StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value?.ToString();
            }

            recordedLongs.Enqueue((instrument.Name, measurement, dict));
        });

        meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
        {
            var dict = new Dictionary<string, string?>(tags.Length, StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value?.ToString();
            }

            recordedDoubles.Enqueue((instrument.Name, measurement, dict));
        });

        meterListener.Start();

        using var client = _fixture.CreateClient();
        var userId = Guid.NewGuid();

        // Create two EUR accounts for this E2E metrics test.
        var sourceResp = await client.PostAsJsonAsync("/api/v1/accounts", new { userId, currency = "EUR" });
        sourceResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var sourceAccount = await sourceResp.Content.ReadFromJsonAsync<AccountDto>(PostgresApiTestFixture.ApiJsonOptions);

        var destResp = await client.PostAsJsonAsync("/api/v1/accounts", new { userId, currency = "EUR" });
        destResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var destAccount = await destResp.Content.ReadFromJsonAsync<AccountDto>(PostgresApiTestFixture.ApiJsonOptions);

        sourceAccount.Should().NotBeNull();
        destAccount.Should().NotBeNull();

        // 1. Live HTTP Deposit
        var depositKey = $"DEP-OBS-E2E-{Guid.NewGuid():N}";
        using (var depositRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/deposits")
        {
            Content = JsonContent.Create(new
            {
                accountId = sourceAccount!.Id,
                amount = 500.00m,
                currency = "EUR",
                description = "Observability E2E deposit"
            })
        })
        {
            depositRequest.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, depositKey);
            depositRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, "obs-e2e-deposit-01");

            var depositResponse = await client.SendAsync(depositRequest);
            depositResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            depositResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName)
                .Should().ContainSingle().Which.Should().Be("obs-e2e-deposit-01");
        }

        // 2. Live HTTP Transfer
        var transferKey = $"TRF-OBS-E2E-{Guid.NewGuid():N}";
        using (var transferRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/transfers")
        {
            Content = JsonContent.Create(new
            {
                sourceAccountId = sourceAccount.Id,
                destinationAccountId = destAccount!.Id,
                amount = 150.00m,
                currency = "EUR",
                description = "Observability E2E transfer"
            })
        })
        {
            transferRequest.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, transferKey);
            transferRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, "obs-e2e-transfer-01");

            var transferResponse = await client.SendAsync(transferRequest);
            transferResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            transferResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName)
                .Should().ContainSingle().Which.Should().Be("obs-e2e-transfer-01");
        }

        recordedLongs.Should().Contain(m =>
            m.Name == LedgerMetrics.TransactionsCountMetricName
            && m.Value == 1
            && m.Tags.GetValueOrDefault("transaction.type") == LedgerMetrics.TransactionTypeDeposit
            && m.Tags.GetValueOrDefault("currency") == "EUR"
            && m.Tags.GetValueOrDefault("outcome") == LedgerMetrics.OutcomeSucceeded);

        recordedLongs.Should().Contain(m =>
            m.Name == LedgerMetrics.TransactionsCountMetricName
            && m.Value == 1
            && m.Tags.GetValueOrDefault("transaction.type") == LedgerMetrics.TransactionTypeTransfer
            && m.Tags.GetValueOrDefault("currency") == "EUR"
            && m.Tags.GetValueOrDefault("outcome") == LedgerMetrics.OutcomeSucceeded);

        recordedDoubles.Should().Contain(m =>
            m.Name == LedgerMetrics.TransferDurationMetricName
            && m.Value >= 0d
            && m.Tags.GetValueOrDefault("currency") == "EUR"
            && m.Tags.GetValueOrDefault("outcome") == LedgerMetrics.OutcomeSucceeded);
    }

    private sealed class UnconfiguredDatabaseFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("ConnectionStrings:DefaultConnection", string.Empty);
        }
    }
}
