using System.Diagnostics;
using CoreBankingLedger.API.Health;
using CoreBankingLedger.API.Observability;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace CoreBankingLedger.Integration.Tests.Api;

public sealed class ObservabilityUnitTests
{
    [Theory]
    [InlineData("Password")]
    [InlineData("user_password")]
    [InlineData("Secret")]
    [InlineData("ClientSecret")]
    [InlineData("Token")]
    [InlineData("AccessToken")]
    [InlineData("ApiKey")]
    [InlineData("api_key")]
    [InlineData("X-Api-Key")]
    [InlineData("Authorization")]
    [InlineData("ConnectionString")]
    [InlineData("connection_string")]
    [InlineData("Credential")]
    [InlineData("PrivateKey")]
    [InlineData("private_key")]
    public void SensitiveDataRedactor_IsSensitiveKey_ShouldMatchSensitiveFieldNamesCaseInsensitively(string keyName)
    {
        SensitiveDataRedactor.IsSensitiveKey(keyName).Should().BeTrue();
    }

    [Theory]
    [InlineData("TransactionId")]
    [InlineData("AccountId")]
    [InlineData("Currency")]
    [InlineData("Reference")]
    [InlineData("CorrelationId")]
    [InlineData("StatusCode")]
    [InlineData("IdempotencyKey")]
    [InlineData("AccountNumber")]
    [InlineData("Amount")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void SensitiveDataRedactor_IsSensitiveKey_ShouldPreserveSafeBankingFields(string? keyName)
    {
        SensitiveDataRedactor.IsSensitiveKey(keyName).Should().BeFalse();
    }

    [Fact]
    public void SensitiveDataRedactionEnricher_ShouldRedactTopLevelAndNestedSensitivePropertiesWhilePreservingSafeFields()
    {
        var sink = new InMemoryLogEventSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With<SensitiveDataRedactionEnricher>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var transactionId = Guid.NewGuid();
        var accountId = Guid.NewGuid();

        logger.Information(
            "Processed transaction {TransactionId} for {AccountId} in {Currency} ref {Reference} corr {CorrelationId} status {StatusCode} with {Password} {Authorization} {ConnectionString} {ApiKey} {Secret} {AccessToken}",
            transactionId,
            accountId,
            "USD",
            "REF-SAFE-001",
            "corr-safe-001",
            200,
            "redaction-test-input-1",
            "redaction-test-input-2",
            "redaction-test-input-3",
            "redaction-test-input-4",
            "redaction-test-input-5",
            "redaction-test-input-6");

        var logEvent = sink.Events.Should().ContainSingle().Subject;

        GetScalarString(logEvent.Properties["Password"]).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(logEvent.Properties["Authorization"]).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(logEvent.Properties["ConnectionString"]).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(logEvent.Properties["ApiKey"]).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(logEvent.Properties["Secret"]).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(logEvent.Properties["AccessToken"]).Should().Be(SensitiveDataRedactor.RedactedValue);

        GetScalarValue(logEvent.Properties["TransactionId"]).Should().Be(transactionId);
        GetScalarValue(logEvent.Properties["AccountId"]).Should().Be(accountId);
        GetScalarString(logEvent.Properties["Currency"]).Should().Be("USD");
        GetScalarString(logEvent.Properties["Reference"]).Should().Be("REF-SAFE-001");
        GetScalarString(logEvent.Properties["CorrelationId"]).Should().Be("corr-safe-001");
        GetScalarValue(logEvent.Properties["StatusCode"]).Should().Be(200);
    }

    [Fact]
    public void SensitiveDataRedactionEnricher_ShouldRecursivelySanitizeStructuresDictionariesAndSequences()
    {
        var enricher = new SensitiveDataRedactionEnricher();
        var nestedStructure = new StructureValue(
        [
            new LogEventProperty("AccountId", new ScalarValue("acc-1001")),
            new LogEventProperty("ClientSecret", new ScalarValue("dummy-value-for-redaction"))
        ]);

        var nestedDictionary = new DictionaryValue(
        [
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                new ScalarValue("Authorization"),
                new ScalarValue("dummy-value-for-redaction")),
            new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                new ScalarValue("Currency"),
                new ScalarValue("EUR"))
        ]);

        var sequence = new SequenceValue([nestedStructure, nestedDictionary]);

        var logEvent = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Information,
            exception: null,
            messageTemplate: new MessageTemplate("Nested payload", []),
            properties:
            [
                new LogEventProperty("PayloadItems", sequence),
                new LogEventProperty("Reference", new ScalarValue("REF-NESTED-01"))
            ]);

        enricher.Enrich(logEvent, new SimplePropertyFactory());

        var sanitizedSequence = logEvent.Properties["PayloadItems"].Should().BeOfType<SequenceValue>().Subject;
        var sanitizedStruct = sanitizedSequence.Elements[0].Should().BeOfType<StructureValue>().Subject;
        var sanitizedDict = sanitizedSequence.Elements[1].Should().BeOfType<DictionaryValue>().Subject;

        GetScalarString(sanitizedStruct.Properties.Single(p => p.Name == "AccountId").Value).Should().Be("acc-1001");
        GetScalarString(sanitizedStruct.Properties.Single(p => p.Name == "ClientSecret").Value)
            .Should().Be(SensitiveDataRedactor.RedactedValue);

        var authEntry = sanitizedDict.Elements.Single(kv => kv.Key.Value?.ToString() == "Authorization");
        var currencyEntry = sanitizedDict.Elements.Single(kv => kv.Key.Value?.ToString() == "Currency");
        GetScalarString(authEntry.Value).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(currencyEntry.Value).Should().Be("EUR");
        GetScalarString(logEvent.Properties["Reference"]).Should().Be("REF-NESTED-01");
    }

    [Fact]
    public void SensitiveDataDestructuringPolicy_ShouldRedactSensitiveObjectAndDictionaryPropertiesWhileKeepingSafeFields()
    {
        var sink = new InMemoryLogEventSink();
        using var logger = new LoggerConfiguration()
            .Destructure.With<SensitiveDataDestructuringPolicy>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var samplePayload = new SampleDiagnosticPayload(
            TransactionId: "TXN-SAFE-9001",
            AccountId: "ACC-SAFE-9001",
            Currency: "USD",
            Reference: "REF-SAFE-9001",
            Password: "redaction-test-input-alpha",
            ApiKey: "redaction-test-input-beta",
            ConnectionString: "redaction-test-input-gamma",
            Nested: new SampleNestedCredentials(
                StatusCode: 201,
                AccessToken: "redaction-test-input-delta",
                PrivateKey: "redaction-test-input-epsilon"),
            Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Authorization"] = "redaction-test-input-zeta",
                ["CorrelationId"] = "corr-header-123"
            });

        logger.Information("Captured payload {@Payload}", samplePayload);

        var logEvent = sink.Events.Should().ContainSingle().Subject;
        var root = logEvent.Properties["Payload"].Should().BeOfType<StructureValue>().Subject;

        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.TransactionId))).Should().Be("TXN-SAFE-9001");
        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.AccountId))).Should().Be("ACC-SAFE-9001");
        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.Currency))).Should().Be("USD");
        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.Reference))).Should().Be("REF-SAFE-9001");

        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.Password))).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.ApiKey))).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(GetProperty(root, nameof(SampleDiagnosticPayload.ConnectionString))).Should().Be(SensitiveDataRedactor.RedactedValue);

        var nested = GetProperty(root, nameof(SampleDiagnosticPayload.Nested)).Should().BeOfType<StructureValue>().Subject;
        GetScalarValue(GetProperty(nested, nameof(SampleNestedCredentials.StatusCode))).Should().Be(201);
        GetScalarString(GetProperty(nested, nameof(SampleNestedCredentials.AccessToken))).Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(GetProperty(nested, nameof(SampleNestedCredentials.PrivateKey))).Should().Be(SensitiveDataRedactor.RedactedValue);

        var headers = GetProperty(root, nameof(SampleDiagnosticPayload.Headers)).Should().BeOfType<DictionaryValue>().Subject;
        GetScalarString(headers.Elements.Single(kv => kv.Key.Value?.ToString() == "Authorization").Value)
            .Should().Be(SensitiveDataRedactor.RedactedValue);
        GetScalarString(headers.Elements.Single(kv => kv.Key.Value?.ToString() == "CorrelationId").Value)
            .Should().Be("corr-header-123");
    }

    [Fact]
    public async Task CorrelationIdMiddleware_WhenHeaderIsValid_ShouldPropagateToItemsResponseActivityAndLogContext()
    {
        var sink = new InMemoryLogEventSink();
        using var logger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .WriteTo.Sink(sink)
            .CreateLogger();

        using var activity = new Activity("unit-test-correlation");
        activity.Start();

        var context = new DefaultHttpContext
        {
            TraceIdentifier = "trace-fallback-01"
        };
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = "corr-client-2026-001";

        var middleware = new CorrelationIdMiddleware(_ =>
        {
            logger.Information("Inside downstream middleware");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        context.Items[CorrelationIdMiddleware.HeaderName].Should().Be("corr-client-2026-001");
        context.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString().Should().Be("corr-client-2026-001");
        activity.GetTagItem("correlation.id").Should().Be("corr-client-2026-001");

        var logEvent = sink.Events.Should().ContainSingle().Subject;
        GetScalarString(logEvent.Properties[CorrelationIdMiddleware.LogPropertyName]).Should().Be("corr-client-2026-001");
    }

    [Theory]
    [InlineData("valid-id\r\n[INF] Forged log line")]
    [InlineData("valid-id\nforged")]
    [InlineData("valid-id\r")]
    [InlineData("null\0byte")]
    [InlineData("tab\tinjected")]
    [InlineData("   ")]
    public async Task CorrelationIdMiddleware_WhenHeaderContainsUnsafeCharactersOrInjection_ShouldRejectAndFallbackSafely(
        string maliciousHeader)
    {
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "safe-trace-id-001"
        };
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = maliciousHeader;

        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(context);

        var resolved = context.Items[CorrelationIdMiddleware.HeaderName] as string;
        resolved.Should().NotBeNullOrWhiteSpace();
        resolved.Should().NotBe(maliciousHeader);
        resolved.Should().NotContain("\r");
        resolved.Should().NotContain("\n");
        CorrelationIdMiddleware.IsValidCorrelationId(resolved).Should().BeTrue();
        context.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString().Should().Be(resolved);
    }

    [Fact]
    public async Task CorrelationIdMiddleware_WhenHeaderExceedsMaxLength_ShouldRejectAndFallbackSafely()
    {
        var oversizedHeader = new string('a', CorrelationIdMiddleware.MaxLength + 1);
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "safe-trace-length-001"
        };
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = oversizedHeader;

        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(context);

        var resolved = context.Items[CorrelationIdMiddleware.HeaderName] as string;
        resolved.Should().NotBeNullOrWhiteSpace();
        resolved!.Length.Should().BeLessOrEqualTo(CorrelationIdMiddleware.MaxLength);
        resolved.Should().NotBe(oversizedHeader);
    }

    [Fact]
    public async Task PostgresReadinessHealthCheck_WhenDbContextIsNotRegistered_ShouldReturnUnhealthyWithoutLeakingDetails()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var healthCheck = new PostgresReadinessHealthCheck(provider, NullLogger<PostgresReadinessHealthCheck>.Instance);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Description.Should().Be("Database is not configured.");
        result.Exception.Should().BeNull();
    }

    private static LogEventPropertyValue GetProperty(StructureValue structure, string name) =>
        structure.Properties.Single(p => p.Name == name).Value;

    private static object? GetScalarValue(LogEventPropertyValue value) =>
        value.Should().BeOfType<ScalarValue>().Subject.Value;

    private static string? GetScalarString(LogEventPropertyValue value) =>
        GetScalarValue(value)?.ToString();

    private sealed record SampleNestedCredentials(
        int StatusCode,
        string AccessToken,
        string PrivateKey);

    private sealed record SampleDiagnosticPayload(
        string TransactionId,
        string AccountId,
        string Currency,
        string Reference,
        string Password,
        string ApiKey,
        string ConnectionString,
        SampleNestedCredentials Nested,
        IDictionary<string, string> Headers);

    private sealed class InMemoryLogEventSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private sealed class SimplePropertyFactory : ILogEventPropertyFactory
    {
        public LogEventProperty CreateProperty(string name, object? value, bool destructureObjects = false) =>
            new(name, new ScalarValue(value));
    }
}
