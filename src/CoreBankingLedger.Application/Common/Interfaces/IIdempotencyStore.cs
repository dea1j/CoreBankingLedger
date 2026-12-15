namespace CoreBankingLedger.Application.Common.Interfaces;

public enum IdempotencyAcquireStatus
{
    Acquired = 0,
    Completed = 1,
    PayloadMismatch = 2,
    InProgress = 3
}

public sealed record IdempotencyCachedResponse(
    int StatusCode,
    string ContentType,
    string ResponseBody);

public sealed record IdempotencyAcquireResult(
    IdempotencyAcquireStatus Status,
    IdempotencyCachedResponse? CachedResponse = null);

public interface IIdempotencyStore
{
    Task<IdempotencyAcquireResult> TryAcquireAsync(
        string key,
        string requestPath,
        string requestHash,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);

    Task CompleteAsync(
        string key,
        int statusCode,
        string contentType,
        string responseBody,
        CancellationToken cancellationToken = default);

    Task ReleaseAsync(
        string key,
        CancellationToken cancellationToken = default);
}
