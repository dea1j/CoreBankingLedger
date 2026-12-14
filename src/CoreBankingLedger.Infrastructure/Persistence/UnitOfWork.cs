using CoreBankingLedger.Domain.Entities.Base;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CoreBankingLedger.Infrastructure.Persistence;

public sealed class UnitOfWork : IUnitOfWork, IAsyncDisposable, IDisposable
{
    private readonly BankingDbContext _dbContext;
    private IDbContextTransaction? _currentTransaction;

    public UnitOfWork(BankingDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var entityId = ex.Entries
                .Select(entry => entry.Entity)
                .OfType<BaseEntity>()
                .Select(entity => entity.Id)
                .FirstOrDefault();

            throw new ConcurrencyException(entityId, ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx
                                           && pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            var message = string.IsNullOrWhiteSpace(pgEx.ConstraintName)
                ? "A duplicate resource conflict occurred while saving changes."
                : $"A duplicate resource conflict occurred for constraint '{pgEx.ConstraintName}'.";

            throw new DuplicateResourceException(message, pgEx.ConstraintName, ex);
        }
    }

    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (_currentTransaction is not null)
        {
            throw new InvalidOperationException("A database transaction is already in progress.");
        }

        _currentTransaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
    }

    public async Task CommitTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (_currentTransaction is null)
        {
            throw new InvalidOperationException("No active database transaction to commit.");
        }

        var transaction = _currentTransaction;
        try
        {
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _currentTransaction = null;
            await transaction.DisposeAsync();
        }
    }

    public async Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (_currentTransaction is null)
        {
            return;
        }

        var transaction = _currentTransaction;
        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            _currentTransaction = null;
            await transaction.DisposeAsync();
            _dbContext.ChangeTracker.Clear();
        }
    }

    public Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return ExecuteInTransactionAsync(
            async ct =>
            {
                await operation(ct);
                return true;
            },
            cancellationToken);
    }

    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (_currentTransaction is not null)
        {
            throw new InvalidOperationException("A database transaction is already in progress.");
        }

        var strategy = _dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(
            operation,
            async (op, ct) =>
            {
                await BeginTransactionAsync(ct);
                try
                {
                    var result = await op(ct);
                    await CommitTransactionAsync(ct);
                    return result;
                }
                catch
                {
                    try
                    {
                        await RollbackTransactionAsync(CancellationToken.None);
                    }
                    catch
                    {
                        // Suppress rollback errors so the original failure is preserved.
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    public void Dispose()
    {
        if (_currentTransaction is null)
        {
            return;
        }

        var transaction = _currentTransaction;
        _currentTransaction = null;
        transaction.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_currentTransaction is null)
        {
            return;
        }

        var transaction = _currentTransaction;
        _currentTransaction = null;
        await transaction.DisposeAsync();
    }
}
