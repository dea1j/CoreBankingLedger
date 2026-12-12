using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Accounts.GetUserAccounts;

public sealed class GetUserAccountsQueryHandler : IQueryHandler<GetUserAccountsQuery, IReadOnlyList<AccountDto>>
{
    private readonly IAccountRepository _accountRepository;

    public GetUserAccountsQueryHandler(IAccountRepository accountRepository)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);

        _accountRepository = accountRepository;
    }

    public async Task<Result<IReadOnlyList<AccountDto>>> Handle(
        GetUserAccountsQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var accounts = await _accountRepository.GetByUserIdAsync(request.UserId, cancellationToken);
        IReadOnlyList<AccountDto> result = accounts.Select(AccountDto.FromEntity).ToArray();

        return Result.Success(result);
    }
}
