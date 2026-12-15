using System.Diagnostics;
using CoreBankingLedger.Application.Common.Results;
using Microsoft.AspNetCore.Mvc;

namespace CoreBankingLedger.API.Extensions;

public static class ResultExtensions
{
    public const string ProblemJsonContentType = "application/problem+json";
    public const string TraceIdExtensionKey = "traceId";
    public const string ErrorCodeExtensionKey = "errorCode";
    public const string ErrorsExtensionKey = "errors";

    internal const string BadRequestTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.5.1";
    internal const string NotFoundTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.5.5";
    internal const string ConflictTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.5.10";
    internal const string UnprocessableEntityTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.5.21";
    internal const string InternalServerErrorTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.6.1";

    public static ProblemDetails ToProblemDetails(this Error error, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(httpContext);

        var (statusCode, title, typeUri) = error.Type switch
        {
            ErrorType.Validation => (StatusCodes.Status400BadRequest, "Validation failed", BadRequestTypeUri),
            ErrorType.NotFound => (StatusCodes.Status404NotFound, "Resource not found", NotFoundTypeUri),
            ErrorType.Conflict => (StatusCodes.Status409Conflict, "Conflict", ConflictTypeUri),
            ErrorType.BusinessRule => (StatusCodes.Status422UnprocessableEntity, "Unprocessable entity", UnprocessableEntityTypeUri),
            _ => (StatusCodes.Status500InternalServerError, "Internal server error", InternalServerErrorTypeUri)
        };

        var detail = string.IsNullOrWhiteSpace(error.Message)
            ? "An unexpected error occurred."
            : error.Message;

        var errorCode = string.IsNullOrWhiteSpace(error.Code)
            ? "Server.UnexpectedError"
            : error.Code;

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Type = typeUri,
            Instance = httpContext.Request.Path.ToString()
        };

        problemDetails.Extensions[TraceIdExtensionKey] = ResolveTraceId(httpContext);
        problemDetails.Extensions[ErrorCodeExtensionKey] = errorCode;

        if (error.Type == ErrorType.Validation && error.ValidationErrors is not null)
        {
            problemDetails.Extensions[ErrorsExtensionKey] = error.ValidationErrors;
        }

        return problemDetails;
    }

    public static ObjectResult ToProblemActionResult(this Result result, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(httpContext);

        if (result.IsSuccess)
        {
            throw new InvalidOperationException(
                "Cannot convert a successful Result into a ProblemDetails action result.");
        }

        var problemDetails = result.Error.ToProblemDetails(httpContext);

        return new ObjectResult(problemDetails)
        {
            StatusCode = problemDetails.Status,
            ContentTypes = { ProblemJsonContentType }
        };
    }

    internal static string ResolveTraceId(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;
}
