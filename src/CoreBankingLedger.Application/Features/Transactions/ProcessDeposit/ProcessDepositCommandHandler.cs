using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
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

    public ProcessDepositCommandHandler(
        IAccountRepository accountRepository,
        ITransactionRepository transactionRepository,
        IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(transactionRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountRepository = accountRepository;
        _transactionRepository = transactionRepository;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<TransactionDto>> Handle(
        ProcessDepositCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reference = request.Reference.Trim();

        var existingTransaction = await _transactionRepository.GetByReferenceAsync(reference, cancellationToken);
        if (existingTransaction is not null)
        {
            return ResolveExistingDeposit(existingTransaction, request, reference);
        }

        try
        {
            return await _unitOfWork.ExecuteInTransactionAsync<Result<TransactionDto>>(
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
                        request.Metadata);

                    _transactionRepository.Add(transaction);
                    _accountRepository.Update(customerAccount);
                    _accountRepository.Update(settlementAccount);

                    await _unitOfWork.SaveChangesAsync(ct);

                    return Result.Success(TransactionDto.FromEntity(transaction));
                },
                cancellationToken);
        }
        catch (ConcurrencyException ex)
        {
            return TransactionErrors.ConcurrencyConflict(ex.EntityId);
        }
        catch (DuplicateResourceException)
        {
            var racedExisting = await _transactionRepository.GetByReferenceAsync(reference, cancellationToken);
            if (racedExisting is not null)
            {
                return ResolveExistingDeposit(racedExisting, request, reference);
            }

            return TransactionErrors.DuplicateReference(reference);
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
