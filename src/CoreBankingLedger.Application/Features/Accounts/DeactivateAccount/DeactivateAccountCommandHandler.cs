using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Telemetry;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;

public sealed class DeactivateAccountCommandHandler : ICommandHandler<DeactivateAccountCommand, AccountDto>
{
    private readonly IAccountRepository _accountRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILedgerMetrics _ledgerMetrics;

    public DeactivateAccountCommandHandler(
        IAccountRepository accountRepository,
        IUnitOfWork unitOfWork,
        ILedgerMetrics? ledgerMetrics = null)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountRepository = accountRepository;
        _unitOfWork = unitOfWork;
        _ledgerMetrics = ledgerMetrics ?? NullLedgerMetrics.Instance;
    }

    public async Task<Result<AccountDto>> Handle(
        DeactivateAccountCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var account = await _accountRepository.GetByIdAsync(request.AccountId, cancellationToken);
        if (account is null)
        {
            return AccountErrors.NotFoundById(request.AccountId);
        }

        if (account.Type != AccountType.Customer)
        {
            return AccountErrors.SystemAccountLifecycleNotAllowed(account.Id);
        }

        if (!account.IsActive)
        {
            return Result.Success(AccountDto.FromEntity(account));
        }

        if (account.CurrentBalance != 0m)
        {
            return AccountErrors.NonZeroBalanceCannotDeactivate(account.Id, account.CurrentBalance);
        }

        account.Deactivate();
        _accountRepository.Update(account);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            _ledgerMetrics.RecordConcurrencyConflict(LedgerMetrics.OperationAccountLifecycle);
            return AccountErrors.ConcurrencyConflict(account.Id);
        }

        return Result.Success(AccountDto.FromEntity(account));
    }
}
