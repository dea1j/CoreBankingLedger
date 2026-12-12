using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Accounts.GetAccountByNumber;

public sealed class GetAccountByNumberQueryHandler : IQueryHandler<GetAccountByNumberQuery, AccountDto>
{
    private readonly IAccountRepository _accountRepository;

    public GetAccountByNumberQueryHandler(IAccountRepository accountRepository)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);

        _accountRepository = accountRepository;
    }

    public async Task<Result<AccountDto>> Handle(
        GetAccountByNumberQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedAccountNumber = request.AccountNumber.Trim();
        var account = await _accountRepository.GetByAccountNumberAsync(normalizedAccountNumber, cancellationToken);
        if (account is null)
        {
            return AccountErrors.NotFoundByNumber(normalizedAccountNumber);
        }

        return Result.Success(AccountDto.FromEntity(account));
    }
}
