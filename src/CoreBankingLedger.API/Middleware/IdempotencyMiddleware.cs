using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreBankingLedger.API.Controllers;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Infrastructure.Persistence.Idempotency;
using Microsoft.AspNetCore.Mvc;

namespace CoreBankingLedger.API.Middleware;

public sealed class IdempotencyMiddleware
{
    public const string IdempotencyKeyHeaderName = TransactionsController.IdempotencyKeyHeaderName;
    public const string IdempotencyReplayedHeaderName = "Idempotency-Replayed";
    public const int MaxIdempotencyKeyLength = 100;

    public const string InvalidKeyErrorCode = "Idempotency.InvalidKey";
    public const string PayloadMismatchErrorCode = "Idempotency.PayloadMismatch";
    public const string RequestInProgressErrorCode = "Idempotency.RequestInProgress";

    private const string DefaultJsonContentType = "application/json; charset=utf-8";
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions ProblemJsonSerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ILogger<IdempotencyMiddleware> _logger;
    private readonly IProblemDetailsService? _problemDetailsService;
    private readonly TimeSpan _ttl;

    public IdempotencyMiddleware(
        RequestDelegate next,
        ILogger<IdempotencyMiddleware> logger,
        IProblemDetailsService? problemDetailsService = null,
        IdempotencyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(logger);

        _next = next;
        _logger = logger;
        _problemDetailsService = problemDetailsService;
        _ttl = options is not null && options.DefaultTtl > TimeSpan.Zero
            ? options.DefaultTtl
            : DefaultTtl;
    }

    public async Task InvokeAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (!HttpMethods.IsPost(httpContext.Request.Method))
        {
            await _next(httpContext);
            return;
        }

        if (!httpContext.Request.Headers.TryGetValue(IdempotencyKeyHeaderName, out var headerValues))
        {
            await _next(httpContext);
            return;
        }

        var idempotencyStore = httpContext.RequestServices.GetService<IIdempotencyStore>();
        if (idempotencyStore is null)
        {
            await _next(httpContext);
            return;
        }

        var distinctNonEmptyKeys = headerValues
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (distinctNonEmptyKeys.Length == 0)
        {
            await _next(httpContext);
            return;
        }

        if (distinctNonEmptyKeys.Length > 1)
        {
            await WriteProblemDetailsAsync(
                httpContext,
                StatusCodes.Status400BadRequest,
                "Invalid idempotency key",
                InvalidKeyErrorCode,
                "Multiple conflicting Idempotency-Key header values were supplied.",
                ResultExtensions.BadRequestTypeUri,
                httpContext.RequestAborted);
            return;
        }

        var idempotencyKey = distinctNonEmptyKeys[0];
        if (idempotencyKey.Length > MaxIdempotencyKeyLength)
        {
            await WriteProblemDetailsAsync(
                httpContext,
                StatusCodes.Status400BadRequest,
                "Invalid idempotency key",
                InvalidKeyErrorCode,
                $"The {IdempotencyKeyHeaderName} header must not exceed {MaxIdempotencyKeyLength} characters.",
                ResultExtensions.BadRequestTypeUri,
                httpContext.RequestAborted);
            return;
        }

        var requestPath = httpContext.Request.Path.Value ?? "/";
        var rawBodyBytes = await ReadRequestBodyBytesAsync(httpContext.Request, httpContext.RequestAborted);
        var requestHash = ComputeRequestHash(httpContext.Request.Method, requestPath, rawBodyBytes);

        var acquireResult = await idempotencyStore.TryAcquireAsync(
            idempotencyKey,
            requestPath,
            requestHash,
            _ttl,
            httpContext.RequestAborted);

        switch (acquireResult.Status)
        {
            case IdempotencyAcquireStatus.Completed:
                await WriteCachedResponseAsync(httpContext, acquireResult.CachedResponse!, httpContext.RequestAborted);
                return;

            case IdempotencyAcquireStatus.PayloadMismatch:
                await WriteProblemDetailsAsync(
                    httpContext,
                    StatusCodes.Status409Conflict,
                    "Idempotency payload mismatch",
                    PayloadMismatchErrorCode,
                    "The Idempotency-Key header was already used with a different request payload or endpoint.",
                    ResultExtensions.ConflictTypeUri,
                    httpContext.RequestAborted);
                return;

            case IdempotencyAcquireStatus.InProgress:
                await WriteProblemDetailsAsync(
                    httpContext,
                    StatusCodes.Status409Conflict,
                    "Idempotent request in progress",
                    RequestInProgressErrorCode,
                    "A request with the same Idempotency-Key is currently being processed. Please retry shortly.",
                    ResultExtensions.ConflictTypeUri,
                    httpContext.RequestAborted);
                return;

            case IdempotencyAcquireStatus.Acquired:
                await ExecuteAndPersistResponseAsync(httpContext, idempotencyStore, idempotencyKey);
                return;

            default:
                throw new InvalidOperationException($"Unsupported idempotency acquire status: {acquireResult.Status}.");
        }
    }

    public static string ComputeRequestHash(string method, string path, string? body)
    {
        var rawBytes = string.IsNullOrEmpty(body)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(body);

        return ComputeRequestHash(method, path, rawBytes);
    }

    public static string ComputeRequestHash(string method, string path, byte[] rawBodyBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(rawBodyBytes);

        var normalizedMethod = method.Trim().ToUpperInvariant();
        var normalizedPath = (path ?? string.Empty).Trim().ToLowerInvariant();
        var canonicalBodyBytes = CanonicalizeBody(rawBodyBytes);

        var prefixBytes = Encoding.UTF8.GetBytes($"{normalizedMethod}:{normalizedPath}:");
        var combined = new byte[prefixBytes.Length + canonicalBodyBytes.Length];
        Buffer.BlockCopy(prefixBytes, 0, combined, 0, prefixBytes.Length);
        Buffer.BlockCopy(canonicalBodyBytes, 0, combined, prefixBytes.Length, canonicalBodyBytes.Length);

        var hash = SHA256.HashData(combined);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task ExecuteAndPersistResponseAsync(
        HttpContext httpContext,
        IIdempotencyStore idempotencyStore,
        string idempotencyKey)
    {
        var originalBodyStream = httpContext.Response.Body;
        await using var responseBuffer = new MemoryStream();
        httpContext.Response.Body = responseBuffer;

        var finalized = false;
        try
        {
            await _next(httpContext);

            var statusCode = httpContext.Response.StatusCode;
            if (statusCode is >= StatusCodes.Status200OK and < StatusCodes.Status300MultipleChoices)
            {
                responseBuffer.Position = 0;
                using var reader = new StreamReader(
                    responseBuffer,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    leaveOpen: true);

                var responseBody = await reader.ReadToEndAsync(CancellationToken.None);
                var contentType = string.IsNullOrWhiteSpace(httpContext.Response.ContentType)
                    ? DefaultJsonContentType
                    : httpContext.Response.ContentType;

                await idempotencyStore.CompleteAsync(
                    idempotencyKey,
                    statusCode,
                    contentType,
                    responseBody,
                    CancellationToken.None);
                finalized = true;
            }
            else
            {
                await idempotencyStore.ReleaseAsync(idempotencyKey, CancellationToken.None);
                finalized = true;
            }

            responseBuffer.Position = 0;
            await responseBuffer.CopyToAsync(originalBodyStream, httpContext.RequestAborted);
        }
        catch
        {
            if (!finalized)
            {
                try
                {
                    await idempotencyStore.ReleaseAsync(idempotencyKey, CancellationToken.None);
                }
                catch (Exception releaseException)
                {
                    _logger.LogWarning(
                        releaseException,
                        "Failed to release in-flight idempotency record for key '{IdempotencyKey}' after unhandled exception.",
                        idempotencyKey);
                }
            }

            throw;
        }
        finally
        {
            httpContext.Response.Body = originalBodyStream;
        }
    }

    private static async Task<byte[]> ReadRequestBodyBytesAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        request.Body.Position = 0;

        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        request.Body.Position = 0;

        return buffer.ToArray();
    }

    private static async Task WriteCachedResponseAsync(
        HttpContext httpContext,
        IdempotencyCachedResponse cachedResponse,
        CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = cachedResponse.StatusCode;
        httpContext.Response.ContentType = string.IsNullOrWhiteSpace(cachedResponse.ContentType)
            ? DefaultJsonContentType
            : cachedResponse.ContentType;
        httpContext.Response.Headers[IdempotencyReplayedHeaderName] = "true";

        if (!string.IsNullOrEmpty(cachedResponse.ResponseBody))
        {
            await httpContext.Response.WriteAsync(cachedResponse.ResponseBody, cancellationToken);
        }
    }

    private async Task WriteProblemDetailsAsync(
        HttpContext httpContext,
        int statusCode,
        string title,
        string errorCode,
        string detail,
        string typeUri,
        CancellationToken cancellationToken)
    {
        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Type = typeUri,
            Instance = httpContext.Request.Path.ToString()
        };

        problemDetails.Extensions[ResultExtensions.TraceIdExtensionKey] = ResultExtensions.ResolveTraceId(httpContext);
        problemDetails.Extensions[ResultExtensions.ErrorCodeExtensionKey] = errorCode;

        httpContext.Response.StatusCode = statusCode;

        if (_problemDetailsService is not null)
        {
            var written = await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = problemDetails
            });

            if (written)
            {
                return;
            }
        }

        httpContext.Response.ContentType = ResultExtensions.ProblemJsonContentType;
        await httpContext.Response.WriteAsJsonAsync(
            problemDetails,
            ProblemJsonSerializerOptions,
            contentType: ResultExtensions.ProblemJsonContentType,
            cancellationToken: cancellationToken);
    }

    private static byte[] CanonicalizeBody(byte[] rawBytes)
    {
        if (rawBytes.Length == 0)
        {
            return Array.Empty<byte>();
        }

        try
        {
            using var document = JsonDocument.Parse(rawBytes);
            using var buffer = new MemoryStream(rawBytes.Length);
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                WriteCanonicalElement(writer, document.RootElement);
            }

            return buffer.ToArray();
        }
        catch (JsonException)
        {
            return rawBytes;
        }
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonicalElement(writer, property.Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;

            case JsonValueKind.Number:
                if (element.TryGetDecimal(out var decimalValue))
                {
                    writer.WriteRawValue(FormatCanonicalDecimal(decimalValue));
                }
                else
                {
                    element.WriteTo(writer);
                }

                break;

            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;

            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static string FormatCanonicalDecimal(decimal value)
    {
        if (value == 0m)
        {
            return "0";
        }

        var text = value.ToString(CultureInfo.InvariantCulture);
        if (text.Contains('.', StringComparison.Ordinal))
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text;
    }
}
