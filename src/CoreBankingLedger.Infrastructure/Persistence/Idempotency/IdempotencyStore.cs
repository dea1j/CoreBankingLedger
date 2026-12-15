using System.Diagnostics;
using CoreBankingLedger.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreBankingLedger.Infrastructure.Persistence.Idempotency;

public sealed class IdempotencyStore : IIdempotencyStore
{
    private const int MaxAcquireAttempts = 3;
    private const int MaxRequestPathLength = 200;
    private const int MaxContentTypeLength = 100;
    private const string DefaultContentType = "application/json; charset=utf-8";

    private readonly BankingDbContext _dbContext;
    private readonly IdempotencyOptions _options;

    public IdempotencyStore(
        BankingDbContext dbContext,
        IdempotencyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
        _options = options ?? new IdempotencyOptions();
    }

    public async Task<IdempotencyAcquireResult> TryAcquireAsync(
        string key,
        string requestPath,
        string requestHash,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);

        var normalizedKey = key.Trim();
        var normalizedPath = Truncate(requestPath.Trim(), MaxRequestPathLength);
        var normalizedHash = requestHash.Trim().ToLowerInvariant();

        for (var attempt = 0; attempt < MaxAcquireAttempts; attempt++)
        {
            if (await TryInsertInFlightRecordAsync(normalizedKey, normalizedPath, normalizedHash, ttl, cancellationToken))
            {
                return new IdempotencyAcquireResult(IdempotencyAcquireStatus.Acquired);
            }

            var existing = await _dbContext.IdempotencyRecords
                .AsNoTracking()
                .SingleOrDefaultAsync(r => r.Key == normalizedKey, cancellationToken);

            if (existing is null)
            {
                // The prior in-flight record was released between our failed insert and lookup; retry acquisition.
                continue;
            }

            if (existing.ExpiresAtUtc <= DateTime.UtcNow)
            {
                await DeleteExpiredRecordAsync(normalizedKey, DateTime.UtcNow, cancellationToken);
                continue;
            }

            if (!HashesMatch(existing.RequestHash, normalizedHash))
            {
                return new IdempotencyAcquireResult(IdempotencyAcquireStatus.PayloadMismatch);
            }

            if (existing.StatusCode.HasValue)
            {
                return new IdempotencyAcquireResult(
                    IdempotencyAcquireStatus.Completed,
                    ToCachedResponse(existing));
            }

            // Another identical request is currently in-flight. Poll briefly for completion or release.
            var pollOutcome = await PollInFlightRecordAsync(normalizedKey, normalizedHash, cancellationToken);
            if (pollOutcome is not null)
            {
                return pollOutcome;
            }

            // Null poll outcome indicates the leader released or expired the record; retry acquisition.
        }

        return new IdempotencyAcquireResult(IdempotencyAcquireStatus.InProgress);
    }

    public async Task CompleteAsync(
        string key,
        int statusCode,
        string contentType,
        string responseBody,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(responseBody);

        var normalizedKey = key.Trim();
        var normalizedContentType = string.IsNullOrWhiteSpace(contentType)
            ? DefaultContentType
            : Truncate(contentType.Trim(), MaxContentTypeLength);

        if (_dbContext.Database.IsRelational())
        {
            await _dbContext.IdempotencyRecords
                .Where(r => r.Key == normalizedKey && r.StatusCode == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(r => r.StatusCode, statusCode)
                        .SetProperty(r => r.ContentType, normalizedContentType)
                        .SetProperty(r => r.ResponseBody, responseBody),
                    cancellationToken);
            return;
        }

        var tracked = await _dbContext.IdempotencyRecords
            .SingleOrDefaultAsync(r => r.Key == normalizedKey && r.StatusCode == null, cancellationToken);

        if (tracked is null)
        {
            return;
        }

        try
        {
            tracked.StatusCode = statusCode;
            tracked.ContentType = normalizedContentType;
            tracked.ResponseBody = responseBody;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _dbContext.Entry(tracked).State = EntityState.Detached;
        }
    }

    public async Task ReleaseAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var normalizedKey = key.Trim();

        if (_dbContext.Database.IsRelational())
        {
            await _dbContext.IdempotencyRecords
                .Where(r => r.Key == normalizedKey && r.StatusCode == null)
                .ExecuteDeleteAsync(cancellationToken);
            return;
        }

        var tracked = await _dbContext.IdempotencyRecords
            .SingleOrDefaultAsync(r => r.Key == normalizedKey && r.StatusCode == null, cancellationToken);

        if (tracked is null)
        {
            return;
        }

        _dbContext.IdempotencyRecords.Remove(tracked);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> TryInsertInFlightRecordAsync(
        string key,
        string requestPath,
        string requestHash,
        TimeSpan ttl,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var record = new IdempotencyRecord
        {
            Key = key,
            RequestPath = requestPath,
            RequestHash = requestHash,
            StatusCode = null,
            ContentType = null,
            ResponseBody = null,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(ttl)
        };

        _dbContext.IdempotencyRecords.Add(record);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return false;
        }
        catch (ArgumentException) when (!_dbContext.Database.IsRelational())
        {
            return false;
        }
        finally
        {
            _dbContext.Entry(record).State = EntityState.Detached;
        }
    }

    private async Task<IdempotencyAcquireResult?> PollInFlightRecordAsync(
        string key,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var waitTimeout = _options.InFlightWaitTimeout;
        if (waitTimeout <= TimeSpan.Zero)
        {
            return new IdempotencyAcquireResult(IdempotencyAcquireStatus.InProgress);
        }

        var minPollMs = Math.Max(1, (int)_options.MinPollInterval.TotalMilliseconds);
        var maxPollMs = Math.Max(minPollMs, (int)_options.MaxPollInterval.TotalMilliseconds);

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < waitTimeout)
        {
            var remaining = waitTimeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var jitterMs = minPollMs == maxPollMs
                ? minPollMs
                : Random.Shared.Next(minPollMs, maxPollMs + 1);

            var delay = TimeSpan.FromMilliseconds(jitterMs);
            if (delay > remaining)
            {
                delay = remaining;
            }

            await Task.Delay(delay, cancellationToken);

            var current = await _dbContext.IdempotencyRecords
                .AsNoTracking()
                .SingleOrDefaultAsync(r => r.Key == key, cancellationToken);

            if (current is null)
            {
                // Leader failed and released the in-flight key.
                return null;
            }

            if (current.ExpiresAtUtc <= DateTime.UtcNow)
            {
                await DeleteExpiredRecordAsync(key, DateTime.UtcNow, cancellationToken);
                return null;
            }

            if (!HashesMatch(current.RequestHash, requestHash))
            {
                return new IdempotencyAcquireResult(IdempotencyAcquireStatus.PayloadMismatch);
            }

            if (current.StatusCode.HasValue)
            {
                return new IdempotencyAcquireResult(
                    IdempotencyAcquireStatus.Completed,
                    ToCachedResponse(current));
            }
        }

        return new IdempotencyAcquireResult(IdempotencyAcquireStatus.InProgress);
    }

    private async Task DeleteExpiredRecordAsync(
        string key,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        if (_dbContext.Database.IsRelational())
        {
            await _dbContext.IdempotencyRecords
                .Where(r => r.Key == key && r.ExpiresAtUtc <= utcNow)
                .ExecuteDeleteAsync(cancellationToken);
            return;
        }

        var expired = await _dbContext.IdempotencyRecords
            .SingleOrDefaultAsync(r => r.Key == key && r.ExpiresAtUtc <= utcNow, cancellationToken);

        if (expired is not null)
        {
            _dbContext.IdempotencyRecords.Remove(expired);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException pgEx
        && string.Equals(pgEx.SqlState, PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal);

    private static bool HashesMatch(string storedHash, string requestHash) =>
        string.Equals(storedHash.Trim(), requestHash, StringComparison.OrdinalIgnoreCase);

    private static IdempotencyCachedResponse ToCachedResponse(IdempotencyRecord record) =>
        new(
            record.StatusCode!.Value,
            string.IsNullOrWhiteSpace(record.ContentType) ? DefaultContentType : record.ContentType,
            record.ResponseBody ?? string.Empty);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
