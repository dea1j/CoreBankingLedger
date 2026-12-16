using System.Diagnostics;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Telemetry;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Services;

namespace CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;

public sealed class ProcessDepositCommandHandler : ICommandHandler<ProcessDepositCommand, TransactionDto>
{
    private readonly IAccountRepository _accountRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILedgerMetrics _ledgerMetrics;
    private readonly IAuditContextAccessor _auditContextAccessor;

    public ProcessDepositCommandHandler(
        IAccountRepository accountRepository,
        ITransactionRepository transactionRepository,
        IUnitOfWork unitOfWork,
        ILedgerMetrics? ledgerMetrics = null,
        IAuditContextAccessor? auditContextAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(transactionRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountRepository = accountRepository;
        _transactionRepository = transactionRepository;
        _unitOfWork = unitOfWork;
        _ledgerMetrics = ledgerMetrics ?? NullLedgerMetrics.Instance;
        _auditContextAccessor = auditContextAccessor ?? NullAuditContextAccessor.Instance;
    }

    public async Task<Result<TransactionDto>> Handle(
        ProcessDepositCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var activity = _ledgerMetrics.StartActivity("ledger.deposit");
        activity?.SetTag("transaction.type", LedgerMetrics.TransactionTypeDeposit);
        activity?.SetTag("currency", request.Currency.ToString());

        var reference = request.Reference.Trim();

        var existingTransaction = await _transactionRepository.GetByReferenceAsync(reference, cancellationToken);
        if (existingTransaction is not null)
        {
            var existingResult = ResolveExistingDeposit(existingTransaction, request, reference);
            RecordDepositOutcome(
                request.Currency,
                existingResult.IsSuccess ? LedgerMetrics.OutcomeIdempotentReplay : LedgerMetrics.OutcomeFailed,
                activity,
                existingResult.IsFailure ? existingResult.Error.Code : null);
            return existingResult;
        }

        try
        {
            var result = await _unitOfWork.ExecuteInTransactionAsync<Result<TransactionDto>>(
                async ct =>
                {
                    var customerAccount = await _accountRepository.GetByIdAsync(request.AccountId, ct);
                    if (customerAccount is null)
                    {
                        return TransactionErrors.AccountNotFound(request.AccountId);
                    }

                    if (customerAccount.Type != AccountType.Customer)
                    {
                        return TransactionErrors.InvalidAccountType(customerAccount.Id, customerAccount.Type);
                    }

                    if (customerAccount.Currency != request.Currency)
                    {
                        return TransactionErrors.CurrencyMismatch(customerAccount.Currency, request.Currency);
                    }

                    if (!customerAccount.IsActive)
                    {
                        return TransactionErrors.AccountInactive(customerAccount.Id);
                    }

                    var settlementAccount = await _accountRepository.GetSystemAccountAsync(
                        AccountType.SystemSettlement,
                        request.Currency,
                        ct);

                    if (settlementAccount is null)
                    {
                        return TransactionErrors.SystemSettlementAccountNotFound(request.Currency);
                    }

                    if (settlementAccount.Type != AccountType.SystemSettlement)
                    {
                        return TransactionErrors.InvalidAccountType(settlementAccount.Id, settlementAccount.Type);
                    }

                    if (settlementAccount.Currency != request.Currency)
                    {
                        return TransactionErrors.CurrencyMismatch(request.Currency, settlementAccount.Currency);
                    }

                    if (!settlementAccount.IsActive)
                    {
                        return TransactionErrors.AccountInactive(settlementAccount.Id);
                    }

                    if (!settlementAccount.AllowNegativeBalance && settlementAccount.CurrentBalance < request.Amount)
                    {
                        return TransactionErrors.InsufficientFunds(
                            settlementAccount.Id,
                            request.Amount,
                            settlementAccount.CurrentBalance);
                    }

                    var transaction = LedgerPostingService.PostDeposit(
                        reference,
                        customerAccount,
                        settlementAccount,
                        request.Amount,
                        request.Description,
                        request.Metadata,
                        _auditContextAccessor.ActorId,
                        _auditContextAccessor.CorrelationId);

                    _transactionRepository.Add(transaction);
                    _accountRepository.Update(customerAccount);
                    _accountRepository.Update(settlementAccount);

                    await _unitOfWork.SaveChangesAsync(ct);

                    return Result.Success(TransactionDto.FromEntity(transaction));
                },
                cancellationToken);

            RecordDepositOutcome(
                request.Currency,
                result.IsSuccess ? LedgerMetrics.OutcomeSucceeded : LedgerMetrics.OutcomeFailed,
                activity,
                result.IsFailure ? result.Error.Code : null);

            return result;
        }
        catch (ConcurrencyException ex)
        {
            _ledgerMetrics.RecordConcurrencyConflict(LedgerMetrics.OperationDeposit);
            var conflictError = TransactionErrors.ConcurrencyConflict(ex.EntityId);
            RecordDepositOutcome(request.Currency, LedgerMetrics.OutcomeFailed, activity, conflictError.Code);
            return conflictError;
        }
        catch (DuplicateResourceException)
        {
            var racedExisting = await _transactionRepository.GetByReferenceAsync(reference, cancellationToken);
            if (racedExisting is not null)
            {
                var racedResult = ResolveExistingDeposit(racedExisting, request, reference);
                RecordDepositOutcome(
                    request.Currency,
                    racedResult.IsSuccess ? LedgerMetrics.OutcomeIdempotentReplay : LedgerMetrics.OutcomeFailed,
                    activity,
                    racedResult.IsFailure ? racedResult.Error.Code : null);
                return racedResult;
            }

            var duplicateError = TransactionErrors.DuplicateReference(reference);
            RecordDepositOutcome(request.Currency, LedgerMetrics.OutcomeFailed, activity, duplicateError.Code);
            return duplicateError;
        }
    }

    private void RecordDepositOutcome(Currency currency, string outcome, Activity? activity, string? errorCode)
    {
        _ledgerMetrics.RecordTransaction(LedgerMetrics.TransactionTypeDeposit, currency, outcome);
        activity?.SetTag("transaction.outcome", outcome);

        if (outcome == LedgerMetrics.OutcomeFailed)
        {
            activity?.SetStatus(ActivityStatusCode.Error, errorCode);
        }
        else
        {
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
    }

    private static Result<TransactionDto> ResolveExistingDeposit(
        Transaction existing,
        ProcessDepositCommand request,
        string reference)
    {
        var matchesRequest = existing.Type == TransactionType.Deposit
            && existing.Amount == request.Amount
            && existing.Currency == request.Currency
            && existing.LedgerEntries.Any(e => e.AccountId == request.AccountId && e.Amount == request.Amount);

        return matchesRequest
            ? Result.Success(TransactionDto.FromEntity(existing))
            : TransactionErrors.IdempotencyConflict(reference);
    }
}
