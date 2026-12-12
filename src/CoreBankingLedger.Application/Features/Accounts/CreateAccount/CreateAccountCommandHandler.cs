using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Accounts.CreateAccount;

public sealed class CreateAccountCommandHandler : ICommandHandler<CreateAccountCommand, AccountDto>
{
    public const int MaxGenerationAttempts = 5;

    private readonly IAccountRepository _accountRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAccountNumberGenerator _accountNumberGenerator;

    public CreateAccountCommandHandler(
        IAccountRepository accountRepository,
        IUnitOfWork unitOfWork,
        IAccountNumberGenerator accountNumberGenerator)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(accountNumberGenerator);

        _accountRepository = accountRepository;
        _unitOfWork = unitOfWork;
        _accountNumberGenerator = accountNumberGenerator;
    }

    public async Task<Result<AccountDto>> Handle(
        CreateAccountCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string resolvedAccountNumber;

        if (request.AccountNumber is not null)
        {
            var trimmedAccountNumber = request.AccountNumber.Trim();
            if (await _accountRepository.ExistsByAccountNumberAsync(trimmedAccountNumber, cancellationToken))
            {
                return AccountErrors.DuplicateAccountNumber(trimmedAccountNumber);
            }

            resolvedAccountNumber = trimmedAccountNumber;
        }
        else
        {
            string? generatedAccountNumber = null;

            for (var attempt = 0; attempt < MaxGenerationAttempts; attempt++)
            {
                var candidate = _accountNumberGenerator.Generate(request.Currency);
                if (!await _accountRepository.ExistsByAccountNumberAsync(candidate, cancellationToken))
                {
                    generatedAccountNumber = candidate;
                    break;
                }
            }

            if (generatedAccountNumber is null)
            {
                return AccountErrors.AccountNumberGenerationFailed();
            }

            resolvedAccountNumber = generatedAccountNumber;
        }

        var account = Account.Create(request.UserId, resolvedAccountNumber, request.Currency);
        _accountRepository.Add(account);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateResourceException)
        {
            return AccountErrors.DuplicateAccountNumber(resolvedAccountNumber);
        }

        return Result.Success(AccountDto.FromEntity(account));
    }
}
