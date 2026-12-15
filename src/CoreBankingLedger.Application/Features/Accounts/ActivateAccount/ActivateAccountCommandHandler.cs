using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Telemetry;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Accounts.ActivateAccount;

public sealed class ActivateAccountCommandHandler : ICommandHandler<ActivateAccountCommand, AccountDto>
{
    private readonly IAccountRepository _accountRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILedgerMetrics _ledgerMetrics;

    public ActivateAccountCommandHandler(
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
        ActivateAccountCommand request,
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

        if (account.IsActive)
        {
            return Result.Success(AccountDto.FromEntity(account));
        }

        account.Activate();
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
