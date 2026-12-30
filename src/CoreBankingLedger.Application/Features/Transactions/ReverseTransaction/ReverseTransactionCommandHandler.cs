using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Exceptions;

namespace CoreBankingLedger.Application.Features.Transactions.ReverseTransaction;

public sealed class ReverseTransactionCommandHandler
    : ICommandHandler<ReverseTransactionCommand, TransactionDto>
{
    private readonly IAccountRepository _accountRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditContextAccessor _auditContextAccessor;

    public ReverseTransactionCommandHandler(
        IAccountRepository accountRepository,
        ITransactionRepository transactionRepository,
        IUnitOfWork unitOfWork,
        IAuditContextAccessor? auditContextAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(transactionRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountRepository = accountRepository;
        _transactionRepository = transactionRepository;
        _unitOfWork = unitOfWork;
        _auditContextAccessor =
            auditContextAccessor ?? NullAuditContextAccessor.Instance;
    }

    public async Task<Result<TransactionDto>> Handle(
        ReverseTransactionCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reference = request.Reference.Trim();

        // Idempotency check.
        var existing = await _transactionRepository.GetByReferenceAsync(
            reference, cancellationToken);

        if (existing is not null)
            return ResolveExistingReversal(existing, request, reference);

        try
        {
            return await _unitOfWork.ExecuteInTransactionAsync<Result<TransactionDto>>(
                async ct =>
                {
                    var original = await _transactionRepository.GetByIdForReversalAsync(
                        request.TransactionId, ct);

                    if (original is null)
                        return TransactionErrors.NotFoundById(request.TransactionId);

                    if (original.Type ==
                        CoreBankingLedger.Domain.Enums.TransactionType.Reversal)
                    {
                        return TransactionErrors.CannotReverseReversal(original.Id);
                    }

                    if (await _transactionRepository.ExistsReversalAsync(
                        original.Id, ct))
                    {
                        return TransactionErrors.AlreadyReversed(original.Id);
                    }

                    if (original.LedgerEntries.Count < 2)
                    {
                        return TransactionErrors.InvalidReversal(
                            original.Id,
                            "The original transaction has incomplete ledger entries.");
                    }

                    // Validate all debit operations before changing any balance.
                    foreach (var entry in original.LedgerEntries)
                    {
                        var account = entry.Account;
                        if (!account.IsActive)
                        {
                            return TransactionErrors.AccountInactive(account.Id);
                        }

                        if (account is null)
                        {
                            return TransactionErrors.InvalidReversal(
                                original.Id,
                                "A ledger entry account could not be loaded.");
                        }

                        // A positive original entry becomes a debit on reversal.
                        if (entry.Amount > 0 &&
                            !account.AllowNegativeBalance &&
                            account.CurrentBalance < entry.Amount)
                        {
                            return TransactionErrors.InsufficientFunds(
                                account.Id,
                                entry.Amount,
                                account.CurrentBalance);
                        }
                    }

                    var reversal = Transaction.CreateReversal(
                        reference,
                        original,
                        request.Description,
                        _auditContextAccessor.ActorId,
                        _auditContextAccessor.CorrelationId);

                    _transactionRepository.Add(reversal);

                    foreach (var entry in original.LedgerEntries)
                    {
                        if (entry.Account is not null)
                            _accountRepository.Update(entry.Account);
                    }

                    await _unitOfWork.SaveChangesAsync(ct);

                    return Result.Success(
                        TransactionDto.FromEntity(reversal));
                },
                cancellationToken);
        }
        catch (ConcurrencyException ex)
        {
            return TransactionErrors.ConcurrencyConflict(ex.EntityId);
        }
        catch (DuplicateResourceException)
        {
            // Another request may have reversed this transaction first.
            var racedExisting = await _transactionRepository.GetByReferenceAsync(
                reference, cancellationToken);

            if (racedExisting is not null)
                return ResolveExistingReversal(
                    racedExisting, request, reference);

            if (await _transactionRepository.ExistsReversalAsync(
                request.TransactionId, cancellationToken))
            {
                return TransactionErrors.AlreadyReversed(
                    request.TransactionId);
            }

            return TransactionErrors.DuplicateReference(reference);
        }
        catch (InvalidOperationException ex)
        {
            return TransactionErrors.InvalidReversal(
                request.TransactionId, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return TransactionErrors.InvalidReversal(
                request.TransactionId, ex.Message);
        }
    }

    private static Result<TransactionDto> ResolveExistingReversal(
        Transaction existing,
        ReverseTransactionCommand request,
        string reference)
    {
        var matchesRequest =
            existing.Type ==
                CoreBankingLedger.Domain.Enums.TransactionType.Reversal
            && existing.OriginalTransactionId == request.TransactionId;

        return matchesRequest
            ? Result.Success(TransactionDto.FromEntity(existing))
            : TransactionErrors.IdempotencyConflict(reference);
    }
}
