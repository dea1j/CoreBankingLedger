using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;

public sealed class GetAccountStatementQueryHandler : IQueryHandler<GetAccountStatementQuery, AccountStatementDto>
{
    private readonly IAccountRepository _accountRepository;
    private readonly ILedgerEntryRepository _ledgerEntryRepository;

    public GetAccountStatementQueryHandler(
        IAccountRepository accountRepository,
        ILedgerEntryRepository ledgerEntryRepository)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(ledgerEntryRepository);

        _accountRepository = accountRepository;
        _ledgerEntryRepository = ledgerEntryRepository;
    }

    public async Task<Result<AccountStatementDto>> Handle(
        GetAccountStatementQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var account = await _accountRepository.GetByIdAsync(request.AccountId, cancellationToken);
        if (account is null)
        {
            return AccountErrors.NotFoundById(request.AccountId);
        }

        var entries = await _ledgerEntryRepository.GetByAccountIdAsync(
            request.AccountId,
            request.FromUtc,
            request.ToUtc,
            request.AfterSequenceNumber,
            request.PageSize,
            cancellationToken);

        var entryDtos = entries
            .Select(LedgerEntryDto.FromEntity)
            .ToList();

        decimal openingBalance;
        decimal closingBalance;
        long? nextSequenceNumber;

        if (entryDtos.Count > 0)
        {
            openingBalance = entryDtos[0].BalanceAfter - entryDtos[0].Amount;
            closingBalance = entryDtos[^1].BalanceAfter;
            nextSequenceNumber = entryDtos.Count == request.PageSize
                ? entryDtos[^1].SequenceNumber
                : null;
        }
        else
        {
            openingBalance = account.CurrentBalance;
            closingBalance = account.CurrentBalance;
            nextSequenceNumber = null;
        }

        var statement = new AccountStatementDto(
            account.Id,
            account.AccountNumber,
            account.Currency,
            account.CurrentBalance,
            openingBalance,
            closingBalance,
            nextSequenceNumber,
            request.PageSize,
            entryDtos);

        return Result.Success(statement);
    }
}
