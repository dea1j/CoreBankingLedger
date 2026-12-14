using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Services;

namespace CoreBankingLedger.Application.Features.Transactions.TransferFunds;

public sealed class TransferFundsCommandHandler : ICommandHandler<TransferFundsCommand, TransactionDto>
{
    public const int MaxConcurrencyRetries = 3;

    private readonly IAccountRepository _accountRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly Func<int, CancellationToken, Task> _retryDelayAsync;

    public TransferFundsCommandHandler(
        IAccountRepository accountRepository,
        ITransactionRepository transactionRepository,
        IUnitOfWork unitOfWork)
        : this(accountRepository, transactionRepository, unitOfWork, DefaultRetryDelayAsync)
    {
    }

    internal TransferFundsCommandHandler(
        IAccountRepository accountRepository,
        ITransactionRepository transactionRepository,
        IUnitOfWork unitOfWork,
        Func<int, CancellationToken, Task> retryDelayAsync)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(transactionRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(retryDelayAsync);

        _accountRepository = accountRepository;
        _transactionRepository = transactionRepository;
        _unitOfWork = unitOfWork;
        _retryDelayAsync = retryDelayAsync;
    }

    public async Task<Result<TransactionDto>> Handle(
        TransferFundsCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reference = request.Reference.Trim();

        // Step 1: Idempotency pre-check.
        var existingTransaction = await _transactionRepository.GetByReferenceAsync(reference, cancellationToken);
        if (existingTransaction is not null)
        {
            return ResolveExistingTransfer(existingTransaction, request, reference);
        }

        // Step 2: Defensive self-transfer guard.
        if (request.SourceAccountId == request.DestinationAccountId)
        {
            return TransactionErrors.SameAccountTransfer(request.SourceAccountId);
        }

        // Step 3: Bounded optimistic concurrency retry loop (1 initial attempt + up to MaxConcurrencyRetries retries).
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _unitOfWork.ExecuteInTransactionAsync<Result<TransactionDto>>(
                    async ct =>
                    {
                        var accounts = await _accountRepository.GetByIdsOrderedAsync(
                            [request.SourceAccountId, request.DestinationAccountId],
                            ct);

                        var sourceAccount = accounts.FirstOrDefault(a => a.Id == request.SourceAccountId);
                        if (sourceAccount is null)
                        {
                            return TransactionErrors.AccountNotFound(request.SourceAccountId);
                        }

                        var destinationAccount = accounts.FirstOrDefault(a => a.Id == request.DestinationAccountId);
                        if (destinationAccount is null)
                        {
                            return TransactionErrors.AccountNotFound(request.DestinationAccountId);
                        }

                        if (sourceAccount.Currency != request.Currency)
                        {
                            return TransactionErrors.CurrencyMismatch(request.Currency, sourceAccount.Currency);
                        }

                        if (destinationAccount.Currency != request.Currency)
                        {
                            return TransactionErrors.CurrencyMismatch(request.Currency, destinationAccount.Currency);
                        }

                        if (!sourceAccount.IsActive)
                        {
                            return TransactionErrors.AccountInactive(sourceAccount.Id);
                        }

                        if (!destinationAccount.IsActive)
                        {
                            return TransactionErrors.AccountInactive(destinationAccount.Id);
                        }

                        if (!sourceAccount.AllowNegativeBalance && sourceAccount.CurrentBalance < request.Amount)
                        {
                            return TransactionErrors.InsufficientFunds(
                                sourceAccount.Id,
                                request.Amount,
                                sourceAccount.CurrentBalance);
                        }

                        var transaction = LedgerPostingService.PostTransfer(
                            reference,
                            sourceAccount,
                            destinationAccount,
                            request.Amount,
                            request.Description,
                            request.Metadata);

                        _transactionRepository.Add(transaction);

                        foreach (var account in accounts)
                        {
                            _accountRepository.Update(account);
                        }

                        await _unitOfWork.SaveChangesAsync(ct);

                        return Result.Success(TransactionDto.FromEntity(transaction));
                    },
                    cancellationToken);
            }
            catch (ConcurrencyException ex)
            {
                if (attempt > MaxConcurrencyRetries)
                {
                    return Result.Failure<TransactionDto>(TransactionErrors.ConcurrencyConflict(ex.EntityId));
                }

                await _retryDelayAsync(attempt, cancellationToken);
            }
            catch (DuplicateResourceException)
            {
                var racedExisting = await _transactionRepository.GetByReferenceAsync(reference, cancellationToken);
                if (racedExisting is not null)
                {
                    return ResolveExistingTransfer(racedExisting, request, reference);
                }

                return TransactionErrors.DuplicateReference(reference);
            }
        }
    }

    private static Result<TransactionDto> ResolveExistingTransfer(
        Transaction existing,
        TransferFundsCommand request,
        string reference)
    {
        var matchesRequest = existing.Type == TransactionType.Transfer
            && existing.Amount == request.Amount
            && existing.Currency == request.Currency
            && existing.LedgerEntries.Any(e => e.AccountId == request.SourceAccountId && e.Amount == -request.Amount)
            && existing.LedgerEntries.Any(e => e.AccountId == request.DestinationAccountId && e.Amount == request.Amount);

        return matchesRequest
            ? Result.Success(TransactionDto.FromEntity(existing))
            : TransactionErrors.IdempotencyConflict(reference);
    }

    private static Task DefaultRetryDelayAsync(int attempt, CancellationToken cancellationToken)
    {
        var baseDelayMs = 15 * (1 << (attempt - 1));
        var jitterMs = Random.Shared.Next(0, 25);
        var delay = TimeSpan.FromMilliseconds(baseDelayMs + jitterMs);
        return Task.Delay(delay, cancellationToken);
    }
}
