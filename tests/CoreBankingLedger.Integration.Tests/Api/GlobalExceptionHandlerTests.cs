using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.API.Middleware;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CoreBankingLedger.Integration.Tests.Api;

public class GlobalExceptionHandlerTests
{
    #region GlobalExceptionHandler Direct Unit Tests

    [Fact]
    public void Constructor_WhenDependenciesAreNull_ShouldThrowArgumentNullException()
    {
        var logger = new RecordingLogger<GlobalExceptionHandler>();
        var env = CreateEnvironment(Environments.Production);

        var actNullLogger = () => new GlobalExceptionHandler(null!, env);
        var actNullEnv = () => new GlobalExceptionHandler(logger, null!);

        actNullLogger.Should().Throw<ArgumentNullException>();
        actNullEnv.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task TryHandleAsync_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var handler = new GlobalExceptionHandler(
            new RecordingLogger<GlobalExceptionHandler>(),
            CreateEnvironment(Environments.Production));

        var actNullContext = async () => await handler.TryHandleAsync(null!, new InvalidOperationException("boom"), CancellationToken.None);
        var actNullException = async () => await handler.TryHandleAsync(new DefaultHttpContext(), null!, CancellationToken.None);

        await actNullContext.Should().ThrowAsync<ArgumentNullException>();
        await actNullException.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task TryHandleAsync_InsufficientFundsException_ShouldReturn422ProblemDetailsAndLogWarning()
    {
        var accountId = Guid.NewGuid();
        var exception = new InsufficientFundsException(accountId, 500m, 120m);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, body, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/withdraw",
            "trace-insufficient-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        contentType.Should().StartWith("application/problem+json");
        body.Should().NotBeNullOrWhiteSpace();

        AssertStandardProblemFields(
            json,
            expectedStatus: 422,
            expectedTitle: "Insufficient funds",
            expectedErrorCode: "Transaction.InsufficientFunds",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/transactions/withdraw",
            expectedTraceId: "trace-insufficient-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.21");

        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning
            && ReferenceEquals(e.Exception, exception)
            && e.Message.Contains("trace-insufficient-001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryHandleAsync_CurrencyMismatchException_ShouldReturn422ProblemDetailsAndLogWarning()
    {
        var exception = new CurrencyMismatchException(Currency.USD, Currency.EUR);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/transfer",
            "trace-currency-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 422,
            expectedTitle: "Currency mismatch",
            expectedErrorCode: "Transaction.CurrencyMismatch",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-currency-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.21");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_InvalidTransferException_ShouldReturn422ProblemDetailsAndLogWarning()
    {
        var exception = new InvalidTransferException("Source and destination accounts must be different.");
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/transfer",
            "trace-transfer-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 422,
            expectedTitle: "Invalid transfer",
            expectedErrorCode: "Transaction.InvalidTransfer",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-transfer-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.21");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_ConcurrencyException_ShouldReturn409ProblemDetailsAndLogWarning()
    {
        var entityId = Guid.NewGuid();
        var exception = new ConcurrencyException(entityId);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/transfer",
            "trace-concurrency-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status409Conflict);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 409,
            expectedTitle: "Concurrency conflict",
            expectedErrorCode: "Ledger.ConcurrencyConflict",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-concurrency-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.10");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_DuplicateResourceException_ShouldReturn409ProblemDetailsAndLogWarning()
    {
        var exception = new DuplicateResourceException(
            "A duplicate resource conflict occurred for constraint 'IX_Transactions_Reference'.",
            "IX_Transactions_Reference");
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/deposit",
            "trace-duplicate-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status409Conflict);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 409,
            expectedTitle: "Duplicate resource",
            expectedErrorCode: "Ledger.DuplicateResource",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/transactions/deposit",
            expectedTraceId: "trace-duplicate-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.10");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_FluentValidationException_ShouldReturn400WithGroupedErrorsAndLogWarning()
    {
        var exception = new ValidationException(new[]
        {
            new ValidationFailure("Amount", "Amount must be greater than zero."),
            new ValidationFailure("Amount", "Amount must have at most 4 decimal places."),
            new ValidationFailure("Amount", "Amount must be greater than zero."),
            new ValidationFailure("Reference", "Reference is required.")
        });
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/deposit",
            "trace-validation-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status400BadRequest);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 400,
            expectedTitle: "Validation failed",
            expectedErrorCode: "Validation.Failed",
            expectedDetail: "One or more validation errors occurred.",
            expectedInstance: "/api/v1/transactions/deposit",
            expectedTraceId: "trace-validation-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.1");

        json.TryGetProperty("errors", out var errorsElement).Should().BeTrue();
        var amountErrors = errorsElement.GetProperty("Amount").EnumerateArray().Select(e => e.GetString()).ToArray();
        amountErrors.Should().Equal(
            "Amount must be greater than zero.",
            "Amount must have at most 4 decimal places.");

        var referenceErrors = errorsElement.GetProperty("Reference").EnumerateArray().Select(e => e.GetString()).ToArray();
        referenceErrors.Should().Equal("Reference is required.");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_ArgumentException_ShouldReturn400ProblemDetailsAndLogWarning()
    {
        var exception = new ArgumentException("Amount must be positive.");
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/accounts",
            "trace-argument-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status400BadRequest);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 400,
            expectedTitle: "Invalid request",
            expectedErrorCode: "Request.InvalidArgument",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/accounts",
            expectedTraceId: "trace-argument-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.1");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_BadHttpRequestException_InProduction_ShouldReturn400WithSafeDetail()
    {
        var internalParserMessage = "Failed to read parameter \"TransferRequest\" from the request body as JSON at line 4.";
        var exception = new BadHttpRequestException(internalParserMessage);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, body, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/transfer",
            "trace-badrequest-prod",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status400BadRequest);
        contentType.Should().StartWith("application/problem+json");
        body.Should().NotContain(internalParserMessage);

        AssertStandardProblemFields(
            json,
            expectedStatus: 400,
            expectedTitle: "Bad request",
            expectedErrorCode: "Request.BadRequest",
            expectedDetail: "The request payload could not be parsed.",
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-badrequest-prod",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.1");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_BadHttpRequestException_InDevelopment_ShouldReturn400WithExceptionMessage()
    {
        var parserMessage = "Malformed JSON token near offset 12.";
        var exception = new BadHttpRequestException(parserMessage);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Development,
            "/api/v1/transactions/transfer",
            "trace-badrequest-dev",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status400BadRequest);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 400,
            expectedTitle: "Bad request",
            expectedErrorCode: "Request.BadRequest",
            expectedDetail: parserMessage,
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-badrequest-dev",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.1");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_KeyNotFoundException_ShouldReturn404ProblemDetailsAndLogWarning()
    {
        var exception = new KeyNotFoundException("Account 'ACC-9999' was not found.");
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/accounts/ACC-9999",
            "trace-notfound-001",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status404NotFound);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 404,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Resource.NotFound",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/accounts/ACC-9999",
            expectedTraceId: "trace-notfound-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.5");

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TryHandleAsync_UnbalancedTransactionException_InProduction_ShouldReturn500WithoutLeakingDetailsAndLogError()
    {
        var txId = Guid.NewGuid();
        var exception = new UnbalancedTransactionException(txId, -42.50m, 2);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, body, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/transactions/transfer",
            "trace-unbalanced-prod",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status500InternalServerError);
        contentType.Should().StartWith("application/problem+json");
        body.Should().NotContain(txId.ToString());
        body.Should().NotContain("-42.50");

        AssertStandardProblemFields(
            json,
            expectedStatus: 500,
            expectedTitle: "Internal server error",
            expectedErrorCode: "Server.UnexpectedError",
            expectedDetail: "An unexpected error occurred.",
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-unbalanced-prod",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.6.1");

        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error
            && ReferenceEquals(e.Exception, exception)
            && e.Message.Contains("trace-unbalanced-prod", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryHandleAsync_UnbalancedTransactionException_InDevelopment_ShouldReturn500WithMessageAndLogError()
    {
        var txId = Guid.NewGuid();
        var exception = new UnbalancedTransactionException(txId, -42.50m, 2);
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Development,
            "/api/v1/transactions/transfer",
            "trace-unbalanced-dev",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status500InternalServerError);
        contentType.Should().StartWith("application/problem+json");

        AssertStandardProblemFields(
            json,
            expectedStatus: 500,
            expectedTitle: "Internal server error",
            expectedErrorCode: "Server.UnexpectedError",
            expectedDetail: exception.Message,
            expectedInstance: "/api/v1/transactions/transfer",
            expectedTraceId: "trace-unbalanced-dev",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.6.1");

        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error
            && ReferenceEquals(e.Exception, exception)
            && e.Message.Contains("trace-unbalanced-dev", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryHandleAsync_WhenResponseHasAlreadyStarted_ShouldReturnFalseAndLogWarning()
    {
        var logger = new RecordingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(logger, CreateEnvironment(Environments.Production));
        var features = new FeatureCollection();
        features.Set<IHttpRequestFeature>(new HttpRequestFeature { Path = "/api/v1/accounts" });
        features.Set<IHttpResponseFeature>(new AlreadyStartedResponseFeature());
        var httpContext = new DefaultHttpContext(features)
        {
            TraceIdentifier = "trace-started-001"
        };

        var handled = await handler.TryHandleAsync(
            httpContext,
            new InvalidOperationException("Late failure"),
            CancellationToken.None);

        handled.Should().BeFalse();
        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning
            && e.Message.Contains("trace-started-001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryHandleAsync_UnhandledException_InProduction_ShouldNotLeakInternalMessageOrStackTrace()
    {
        const string internalDetail = "Internal ledger subsystem failure on shard-07-node-internal";
        Exception caughtException;
        try
        {
            ThrowSimulatedInternalFailure(internalDetail);
            throw new InvalidOperationException("Unreachable");
        }
        catch (Exception ex)
        {
            caughtException = ex;
        }

        caughtException.StackTrace.Should().NotBeNullOrWhiteSpace();
        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, body, json) = await InvokeHandlerAsync(
            caughtException,
            Environments.Production,
            "/api/v1/accounts",
            "trace-unexpected-prod",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status500InternalServerError);
        contentType.Should().StartWith("application/problem+json");

        body.Should().NotContain(internalDetail);
        body.Should().NotContain(nameof(ThrowSimulatedInternalFailure));
        body.Should().NotContain("StackTrace");
        body.Should().NotContain("stackTrace");
        body.Should().NotContain("System.InvalidOperationException");

        AssertStandardProblemFields(
            json,
            expectedStatus: 500,
            expectedTitle: "Internal server error",
            expectedErrorCode: "Server.UnexpectedError",
            expectedDetail: "An unexpected error occurred.",
            expectedInstance: "/api/v1/accounts",
            expectedTraceId: "trace-unexpected-prod",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.6.1");

        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error
            && ReferenceEquals(e.Exception, caughtException)
            && e.Message.Contains("trace-unexpected-prod", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryHandleAsync_UnhandledException_InDevelopment_ShouldIncludeExceptionMessageWithoutStackTrace()
    {
        const string diagnosticMessage = "Simulated diagnostic failure in development.";
        Exception caughtException;
        try
        {
            ThrowSimulatedInternalFailure(diagnosticMessage);
            throw new InvalidOperationException("Unreachable");
        }
        catch (Exception ex)
        {
            caughtException = ex;
        }

        var logger = new RecordingLogger<GlobalExceptionHandler>();

        var (handled, statusCode, contentType, body, json) = await InvokeHandlerAsync(
            caughtException,
            Environments.Development,
            "/api/v1/accounts",
            "trace-unexpected-dev",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status500InternalServerError);
        contentType.Should().StartWith("application/problem+json");
        body.Should().NotContain(nameof(ThrowSimulatedInternalFailure));

        AssertStandardProblemFields(
            json,
            expectedStatus: 500,
            expectedTitle: "Internal server error",
            expectedErrorCode: "Server.UnexpectedError",
            expectedDetail: diagnosticMessage,
            expectedInstance: "/api/v1/accounts",
            expectedTraceId: "trace-unexpected-dev",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.6.1");

        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error
            && e.Message.Contains("trace-unexpected-dev", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryHandleAsync_WhenActivityIsActive_ShouldPreferActivityIdAsTraceId()
    {
        using var activity = new Activity("TestOperation");
        activity.Start();

        var logger = new RecordingLogger<GlobalExceptionHandler>();
        var exception = new KeyNotFoundException("Missing resource.");

        var (handled, statusCode, _, _, json) = await InvokeHandlerAsync(
            exception,
            Environments.Production,
            "/api/v1/accounts/missing",
            "fallback-trace-id",
            logger);

        handled.Should().BeTrue();
        statusCode.Should().Be(StatusCodes.Status404NotFound);
        json.GetProperty("traceId").GetString().Should().Be(activity.Id);
    }

    [Fact]
    public async Task TryHandleAsync_WhenProblemDetailsServiceDeclinesWrite_ShouldFallbackToDirectProblemJson()
    {
        var logger = new RecordingLogger<GlobalExceptionHandler>();
        var handler = new GlobalExceptionHandler(
            logger,
            CreateEnvironment(Environments.Production),
            new DecliningProblemDetailsService());

        var httpContext = new DefaultHttpContext
        {
            TraceIdentifier = "trace-fallback-001"
        };
        httpContext.Request.Path = "/api/v1/accounts/404";
        httpContext.Response.Body = new MemoryStream();

        var handled = await handler.TryHandleAsync(
            httpContext,
            new KeyNotFoundException("Account not found."),
            CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        httpContext.Response.ContentType.Should().StartWith("application/problem+json");

        httpContext.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(httpContext.Response.Body);
        AssertStandardProblemFields(
            doc.RootElement,
            expectedStatus: 404,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Resource.NotFound",
            expectedDetail: "Account not found.",
            expectedInstance: "/api/v1/accounts/404",
            expectedTraceId: "trace-fallback-001",
            expectedType: "https://tools.ietf.org/html/rfc9110#section-15.5.5");
    }

    #endregion

    #region ResultExtensions Tests

    [Fact]
    public void ToProblemDetails_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var httpContext = CreateHttpContext("/api/v1/accounts", "trace-null");
        var error = Error.NotFound("Account.NotFound", "Account was not found.");

        var actNullError = () => ((Error)null!).ToProblemDetails(httpContext);
        var actNullContext = () => error.ToProblemDetails(null!);

        actNullError.Should().Throw<ArgumentNullException>();
        actNullContext.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ToProblemDetails_ValidationWithErrors_ShouldReturn400WithErrorsExtension()
    {
        var validationErrors = new ReadOnlyDictionary<string, string[]>(
            new Dictionary<string, string[]>
            {
                ["Amount"] = ["Amount must be greater than zero."],
                ["Currency"] = ["Currency is invalid."]
            });

        var error = Error.Validation(
            "Validation.Failed",
            "One or more validation errors occurred.",
            validationErrors);

        var httpContext = CreateHttpContext("/api/v1/transactions/deposit", "trace-ext-validation");

        var problem = error.ToProblemDetails(httpContext);

        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Title.Should().Be("Validation failed");
        problem.Detail.Should().Be("One or more validation errors occurred.");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.1");
        problem.Instance.Should().Be("/api/v1/transactions/deposit");
        problem.Extensions["traceId"].Should().Be("trace-ext-validation");
        problem.Extensions["errorCode"].Should().Be("Validation.Failed");
        problem.Extensions.Should().ContainKey("errors");
        problem.Extensions["errors"].Should().BeSameAs(validationErrors);
    }

    [Fact]
    public void ToProblemDetails_ValidationWithoutErrorsDictionary_ShouldOmitErrorsExtension()
    {
        var error = Error.Validation("Validation.InvalidInput", "Request payload is invalid.");
        var httpContext = CreateHttpContext("/api/v1/accounts", "trace-ext-val-empty");

        var problem = error.ToProblemDetails(httpContext);

        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Extensions["errorCode"].Should().Be("Validation.InvalidInput");
        problem.Extensions.Should().NotContainKey("errors");
    }

    [Fact]
    public void ToProblemDetails_NotFound_ShouldReturn404()
    {
        var error = Error.NotFound("Account.NotFound", "Account was not found.");
        var httpContext = CreateHttpContext("/api/v1/accounts/123", "trace-ext-notfound");

        var problem = error.ToProblemDetails(httpContext);

        problem.Status.Should().Be(StatusCodes.Status404NotFound);
        problem.Title.Should().Be("Resource not found");
        problem.Detail.Should().Be("Account was not found.");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.5");
        problem.Instance.Should().Be("/api/v1/accounts/123");
        problem.Extensions["traceId"].Should().Be("trace-ext-notfound");
        problem.Extensions["errorCode"].Should().Be("Account.NotFound");
    }

    [Fact]
    public void ToProblemDetails_Conflict_ShouldReturn409()
    {
        var error = Error.Conflict("Transaction.DuplicateReference", "Transaction reference already exists.");
        var httpContext = CreateHttpContext("/api/v1/transactions/transfer", "trace-ext-conflict");

        var problem = error.ToProblemDetails(httpContext);

        problem.Status.Should().Be(StatusCodes.Status409Conflict);
        problem.Title.Should().Be("Conflict");
        problem.Detail.Should().Be("Transaction reference already exists.");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.10");
        problem.Instance.Should().Be("/api/v1/transactions/transfer");
        problem.Extensions["traceId"].Should().Be("trace-ext-conflict");
        problem.Extensions["errorCode"].Should().Be("Transaction.DuplicateReference");
    }

    [Fact]
    public void ToProblemDetails_BusinessRule_ShouldReturn422()
    {
        var error = Error.BusinessRule("Transaction.InsufficientFunds", "Account has insufficient available balance.");
        var httpContext = CreateHttpContext("/api/v1/transactions/withdraw", "trace-ext-business");

        var problem = error.ToProblemDetails(httpContext);

        problem.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        problem.Title.Should().Be("Unprocessable entity");
        problem.Detail.Should().Be("Account has insufficient available balance.");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.21");
        problem.Instance.Should().Be("/api/v1/transactions/withdraw");
        problem.Extensions["traceId"].Should().Be("trace-ext-business");
        problem.Extensions["errorCode"].Should().Be("Transaction.InsufficientFunds");
    }

    [Fact]
    public void ToProblemDetails_UnknownOrNoneErrorType_ShouldFallbackTo500()
    {
        var httpContext = CreateHttpContext("/api/v1/accounts", "trace-ext-fallback");
        var unknownError = new Error("Custom.Unknown", "Unmapped error type.", (ErrorType)999);

        var unknownProblem = unknownError.ToProblemDetails(httpContext);
        unknownProblem.Status.Should().Be(StatusCodes.Status500InternalServerError);
        unknownProblem.Title.Should().Be("Internal server error");
        unknownProblem.Detail.Should().Be("Unmapped error type.");
        unknownProblem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.6.1");
        unknownProblem.Extensions["errorCode"].Should().Be("Custom.Unknown");
        unknownProblem.Extensions["traceId"].Should().Be("trace-ext-fallback");

        var noneProblem = Error.None.ToProblemDetails(httpContext);
        noneProblem.Status.Should().Be(StatusCodes.Status500InternalServerError);
        noneProblem.Detail.Should().Be("An unexpected error occurred.");
        noneProblem.Extensions["errorCode"].Should().Be("Server.UnexpectedError");
    }

    [Fact]
    public void ToProblemActionResult_WhenResultIsSuccess_ShouldThrowInvalidOperationException()
    {
        var httpContext = CreateHttpContext("/api/v1/accounts", "trace-success");

        var actNonGeneric = () => Result.Success().ToProblemActionResult(httpContext);
        var actGeneric = () => Result.Success(Guid.NewGuid()).ToProblemActionResult(httpContext);

        actNonGeneric.Should().Throw<InvalidOperationException>();
        actGeneric.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ToProblemActionResult_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var httpContext = CreateHttpContext("/api/v1/accounts", "trace-null-action");
        var failure = Result.Failure(Error.NotFound("Account.NotFound", "Not found."));

        var actNullResult = () => ((Result)null!).ToProblemActionResult(httpContext);
        var actNullContext = () => failure.ToProblemActionResult(null!);

        actNullResult.Should().Throw<ArgumentNullException>();
        actNullContext.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ToProblemActionResult_WhenResultIsFailure_ShouldReturnObjectResultWithProblemJsonContentType()
    {
        var httpContext = CreateHttpContext("/api/v1/accounts/42", "trace-action-failure");
        Result<Guid> failureResult = Error.BusinessRule("Account.Frozen", "Account is frozen and cannot be debited.");

        var actionResult = failureResult.ToProblemActionResult(httpContext);

        actionResult.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        actionResult.ContentTypes.Should().Contain("application/problem+json");
        actionResult.Value.Should().BeOfType<ProblemDetails>();

        var problem = (ProblemDetails)actionResult.Value!;
        problem.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        problem.Detail.Should().Be("Account is frozen and cannot be debited.");
        problem.Instance.Should().Be("/api/v1/accounts/42");
        problem.Extensions["traceId"].Should().Be("trace-action-failure");
        problem.Extensions["errorCode"].Should().Be("Account.Frozen");
    }

    #endregion

    #region WebApplicationFactory End-to-End Pipeline Tests

    [Fact]
    public void WebApplicationFactory_ShouldRegisterGlobalExceptionHandlerAndProblemDetailsService()
    {
        using var factory = new WebApplicationFactory<Program>();

        var exceptionHandlers = factory.Services.GetServices<IExceptionHandler>().ToList();
        exceptionHandlers.Should().ContainSingle(handler => handler is GlobalExceptionHandler);

        var problemDetailsService = factory.Services.GetService<IProblemDetailsService>();
        problemDetailsService.Should().NotBeNull();
    }

    [Fact]
    public async Task WebApplicationFactory_Pipeline_ShouldConvertThrownExceptionsToRfc7807ProblemJson()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Production);
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<IStartupFilter, TestExceptionEndpointStartupFilter>();
                });
            });

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        // 1. Domain business rule exception -> 422
        var insufficientFundsResponse = await client.GetAsync("/__test/throw/insufficient-funds");
        insufficientFundsResponse.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        insufficientFundsResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var insufficientFundsBody = await insufficientFundsResponse.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(insufficientFundsBody))
        {
            var root = doc.RootElement;
            root.GetProperty("status").GetInt32().Should().Be(422);
            root.GetProperty("title").GetString().Should().Be("Insufficient funds");
            root.GetProperty("errorCode").GetString().Should().Be("Transaction.InsufficientFunds");
            root.GetProperty("instance").GetString().Should().Be("/__test/throw/insufficient-funds");
            root.GetProperty("type").GetString().Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.21");
            root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        }

        // 2. FluentValidation exception -> 400 with grouped errors
        var validationResponse = await client.GetAsync("/__test/throw/validation");
        validationResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        validationResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var validationBody = await validationResponse.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(validationBody))
        {
            var root = doc.RootElement;
            root.GetProperty("status").GetInt32().Should().Be(400);
            root.GetProperty("title").GetString().Should().Be("Validation failed");
            root.GetProperty("errorCode").GetString().Should().Be("Validation.Failed");
            root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
            root.GetProperty("errors").GetProperty("Amount")[0].GetString().Should().Be("Amount must be positive.");
        }

        // 3. Unhandled exception in Production -> 500 without leaking internal details or stack trace
        var unexpectedResponse = await client.GetAsync("/__test/throw/unexpected");
        unexpectedResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        unexpectedResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var unexpectedBody = await unexpectedResponse.Content.ReadAsStringAsync();
        unexpectedBody.Should().NotContain("Internal diagnostic marker 98765");
        unexpectedBody.Should().NotContain(nameof(TestExceptionEndpointStartupFilter));

        using (var doc = JsonDocument.Parse(unexpectedBody))
        {
            var root = doc.RootElement;
            root.GetProperty("status").GetInt32().Should().Be(500);
            root.GetProperty("title").GetString().Should().Be("Internal server error");
            root.GetProperty("errorCode").GetString().Should().Be("Server.UnexpectedError");
            root.GetProperty("detail").GetString().Should().Be("An unexpected error occurred.");
            root.GetProperty("instance").GetString().Should().Be("/__test/throw/unexpected");
            root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public async Task WebApplicationFactory_Pipeline_InDevelopment_ShouldReturnProblemJsonWithoutStackTrace()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<IStartupFilter, TestExceptionEndpointStartupFilter>();
                });
            });

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/__test/throw/unexpected");
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(nameof(TestExceptionEndpointStartupFilter));
        body.Should().NotContain("StackTrace");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(500);
        root.GetProperty("title").GetString().Should().Be("Internal server error");
        root.GetProperty("errorCode").GetString().Should().Be("Server.UnexpectedError");
        root.GetProperty("detail").GetString().Should().Be("Internal diagnostic marker 98765");
        root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task WebApplicationFactory_ProblemDetailsService_ShouldEnrichTraceIdWhenMissingAndPreserveExisting()
    {
        using var factory = new WebApplicationFactory<Program>();
        var problemDetailsService = factory.Services.GetRequiredService<IProblemDetailsService>();

        var httpContext = new DefaultHttpContext
        {
            TraceIdentifier = "trace-di-enrichment-001"
        };
        httpContext.Response.Body = new MemoryStream();
        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;

        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status404NotFound,
            Title = "Not Found"
        };

        var written = await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails
        });

        written.Should().BeTrue();
        httpContext.Response.Body.Position = 0;
        using (var doc = await JsonDocument.ParseAsync(httpContext.Response.Body))
        {
            doc.RootElement.GetProperty("traceId").GetString().Should().Be("trace-di-enrichment-001");
        }

        var existingTraceContext = new DefaultHttpContext
        {
            TraceIdentifier = "trace-should-not-overwrite"
        };
        existingTraceContext.Response.Body = new MemoryStream();
        existingTraceContext.Response.StatusCode = StatusCodes.Status400BadRequest;

        var existingTraceProblem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Bad Request"
        };
        existingTraceProblem.Extensions["traceId"] = "custom-existing-trace-id";

        var writtenExisting = await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = existingTraceContext,
            ProblemDetails = existingTraceProblem
        });

        writtenExisting.Should().BeTrue();
        existingTraceContext.Response.Body.Position = 0;
        using (var doc = await JsonDocument.ParseAsync(existingTraceContext.Response.Body))
        {
            doc.RootElement.GetProperty("traceId").GetString().Should().Be("custom-existing-trace-id");
        }
    }

    #endregion

    #region Helpers

    private static async Task<(bool Handled, int StatusCode, string? ContentType, string Body, JsonElement Json)> InvokeHandlerAsync(
        Exception exception,
        string environmentName,
        string path,
        string traceIdentifier,
        RecordingLogger<GlobalExceptionHandler> logger)
    {
        var handler = new GlobalExceptionHandler(logger, CreateEnvironment(environmentName));
        var httpContext = CreateHttpContext(path, traceIdentifier);
        httpContext.Response.Body = new MemoryStream();

        var handled = await handler.TryHandleAsync(httpContext, exception, CancellationToken.None);

        httpContext.Response.Body.Position = 0;
        using var reader = new StreamReader(httpContext.Response.Body);
        var body = await reader.ReadToEndAsync();
        using var document = JsonDocument.Parse(body);

        return (handled, httpContext.Response.StatusCode, httpContext.Response.ContentType, body, document.RootElement.Clone());
    }

    private static DefaultHttpContext CreateHttpContext(string path, string traceIdentifier)
    {
        var context = new DefaultHttpContext
        {
            TraceIdentifier = traceIdentifier
        };
        context.Request.Path = path;
        return context;
    }

    private static void AssertStandardProblemFields(
        JsonElement json,
        int expectedStatus,
        string expectedTitle,
        string expectedErrorCode,
        string expectedDetail,
        string expectedInstance,
        string expectedTraceId,
        string expectedType)
    {
        json.GetProperty("status").GetInt32().Should().Be(expectedStatus);
        json.GetProperty("title").GetString().Should().Be(expectedTitle);
        json.GetProperty("errorCode").GetString().Should().Be(expectedErrorCode);
        json.GetProperty("detail").GetString().Should().Be(expectedDetail);
        json.GetProperty("instance").GetString().Should().Be(expectedInstance);
        json.GetProperty("traceId").GetString().Should().Be(expectedTraceId);
        json.GetProperty("type").GetString().Should().Be(expectedType);
    }

    private static void ThrowSimulatedInternalFailure(string message) =>
        throw new InvalidOperationException(message);

    private static IHostEnvironment CreateEnvironment(string environmentName) =>
        new StubHostEnvironment(environmentName);

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "CoreBankingLedger.API";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class DecliningProblemDetailsService : IProblemDetailsService
    {
        public ValueTask WriteAsync(ProblemDetailsContext context) => ValueTask.CompletedTask;
        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context) => ValueTask.FromResult(false);
    }

    private sealed class AlreadyStartedResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private sealed class TestExceptionEndpointStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                next(app);

                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Path == "/__test/throw/insufficient-funds")
                    {
                        throw new InsufficientFundsException(Guid.NewGuid(), 250m, 50m);
                    }

                    if (context.Request.Path == "/__test/throw/validation")
                    {
                        throw new ValidationException(new[]
                        {
                            new ValidationFailure("Amount", "Amount must be positive.")
                        });
                    }

                    if (context.Request.Path == "/__test/throw/unexpected")
                    {
                        throw new InvalidOperationException("Internal diagnostic marker 98765");
                    }

                    await nextMiddleware(context);
                });
            };
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogEntry(logLevel, exception, formatter(state, exception)));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed record LogEntry(LogLevel Level, Exception? Exception, string Message);

    #endregion
}
