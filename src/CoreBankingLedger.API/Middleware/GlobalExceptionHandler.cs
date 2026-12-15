using System.Text.Json;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.Domain.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace CoreBankingLedger.API.Middleware;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private const string GenericServerErrorDetail = "An unexpected error occurred.";
    private const string GenericBadRequestDetail = "The request payload could not be parsed.";
    private const string ValidationFailedDetail = "One or more validation errors occurred.";

    private static readonly JsonSerializerOptions ProblemJsonSerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;
    private readonly IProblemDetailsService? _problemDetailsService;

    public GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IHostEnvironment environment,
        IProblemDetailsService? problemDetailsService = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(environment);

        _logger = logger;
        _environment = environment;
        _problemDetailsService = problemDetailsService;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        var traceId = ResultExtensions.ResolveTraceId(httpContext);

        if (httpContext.Response.HasStarted)
        {
            _logger.LogWarning(
                exception,
                "The response has already started; GlobalExceptionHandler cannot write ProblemDetails. TraceId: {TraceId}, Path: {Path}",
                traceId,
                httpContext.Request.Path.Value);
            return false;
        }

        var mapping = MapException(exception);

        LogException(exception, mapping, traceId, httpContext.Request.Path.Value);

        var problemDetails = new ProblemDetails
        {
            Status = mapping.StatusCode,
            Title = mapping.Title,
            Detail = mapping.Detail,
            Type = mapping.TypeUri,
            Instance = httpContext.Request.Path.ToString()
        };

        problemDetails.Extensions[ResultExtensions.TraceIdExtensionKey] = traceId;
        problemDetails.Extensions[ResultExtensions.ErrorCodeExtensionKey] = mapping.ErrorCode;

        if (mapping.Errors is not null)
        {
            problemDetails.Extensions[ResultExtensions.ErrorsExtensionKey] = mapping.Errors;
        }

        httpContext.Response.StatusCode = mapping.StatusCode;

        if (_problemDetailsService is not null)
        {
            var written = await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = problemDetails,
                Exception = exception
            });

            if (written)
            {
                return true;
            }
        }

        httpContext.Response.ContentType = ResultExtensions.ProblemJsonContentType;
        await httpContext.Response.WriteAsJsonAsync(
            problemDetails,
            ProblemJsonSerializerOptions,
            contentType: ResultExtensions.ProblemJsonContentType,
            cancellationToken: cancellationToken);

        return true;
    }

    private ExceptionMapping MapException(Exception exception) => exception switch
    {
        InsufficientFundsException ex => new ExceptionMapping(
            StatusCodes.Status422UnprocessableEntity,
            "Insufficient funds",
            "Transaction.InsufficientFunds",
            ex.Message,
            ResultExtensions.UnprocessableEntityTypeUri),

        CurrencyMismatchException ex => new ExceptionMapping(
            StatusCodes.Status422UnprocessableEntity,
            "Currency mismatch",
            "Transaction.CurrencyMismatch",
            ex.Message,
            ResultExtensions.UnprocessableEntityTypeUri),

        InvalidTransferException ex => new ExceptionMapping(
            StatusCodes.Status422UnprocessableEntity,
            "Invalid transfer",
            "Transaction.InvalidTransfer",
            ex.Message,
            ResultExtensions.UnprocessableEntityTypeUri),

        ConcurrencyException ex => new ExceptionMapping(
            StatusCodes.Status409Conflict,
            "Concurrency conflict",
            "Ledger.ConcurrencyConflict",
            ex.Message,
            ResultExtensions.ConflictTypeUri),

        DuplicateResourceException ex => new ExceptionMapping(
            StatusCodes.Status409Conflict,
            "Duplicate resource",
            "Ledger.DuplicateResource",
            ex.Message,
            ResultExtensions.ConflictTypeUri),

        ValidationException ex => new ExceptionMapping(
            StatusCodes.Status400BadRequest,
            "Validation failed",
            "Validation.Failed",
            ValidationFailedDetail,
            ResultExtensions.BadRequestTypeUri,
            GroupValidationErrors(ex)),

        ArgumentException ex => new ExceptionMapping(
            StatusCodes.Status400BadRequest,
            "Invalid request",
            "Request.InvalidArgument",
            ex.Message,
            ResultExtensions.BadRequestTypeUri),

        BadHttpRequestException ex => new ExceptionMapping(
            StatusCodes.Status400BadRequest,
            "Bad request",
            "Request.BadRequest",
            _environment.IsDevelopment() && !string.IsNullOrWhiteSpace(ex.Message)
                ? ex.Message
                : GenericBadRequestDetail,
            ResultExtensions.BadRequestTypeUri),

        KeyNotFoundException ex => new ExceptionMapping(
            StatusCodes.Status404NotFound,
            "Resource not found",
            "Resource.NotFound",
            ex.Message,
            ResultExtensions.NotFoundTypeUri),

        UnbalancedTransactionException ex => CreateUnexpectedServerErrorMapping(ex),

        _ => CreateUnexpectedServerErrorMapping(exception)
    };

    private ExceptionMapping CreateUnexpectedServerErrorMapping(Exception exception)
    {
        var detail = _environment.IsDevelopment() && !string.IsNullOrWhiteSpace(exception.Message)
            ? exception.Message
            : GenericServerErrorDetail;

        return new ExceptionMapping(
            StatusCodes.Status500InternalServerError,
            "Internal server error",
            "Server.UnexpectedError",
            detail,
            ResultExtensions.InternalServerErrorTypeUri);
    }

    private static IReadOnlyDictionary<string, string[]> GroupValidationErrors(ValidationException exception)
    {
        return exception.Errors
            .Where(failure => failure is not null)
            .GroupBy(failure => failure.PropertyName ?? string.Empty)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(failure => failure.ErrorMessage)
                    .Where(message => !string.IsNullOrWhiteSpace(message))
                    .Distinct()
                    .ToArray());
    }

    private void LogException(Exception exception, ExceptionMapping mapping, string traceId, string? path)
    {
        if (mapping.StatusCode >= StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(
                exception,
                "Unhandled exception processed by GlobalExceptionHandler. TraceId: {TraceId}, ErrorCode: {ErrorCode}, StatusCode: {StatusCode}, Path: {Path}",
                traceId,
                mapping.ErrorCode,
                mapping.StatusCode,
                path);
        }
        else
        {
            _logger.LogWarning(
                exception,
                "Handled client or domain exception processed by GlobalExceptionHandler. TraceId: {TraceId}, ErrorCode: {ErrorCode}, StatusCode: {StatusCode}, Path: {Path}",
                traceId,
                mapping.ErrorCode,
                mapping.StatusCode,
                path);
        }
    }

    private sealed record ExceptionMapping(
        int StatusCode,
        string Title,
        string ErrorCode,
        string Detail,
        string TypeUri,
        IReadOnlyDictionary<string, string[]>? Errors = null);
}
