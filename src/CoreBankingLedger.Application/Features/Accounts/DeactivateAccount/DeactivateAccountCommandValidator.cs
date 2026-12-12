using FluentValidation;

namespace CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;

public sealed class DeactivateAccountCommandValidator : AbstractValidator<DeactivateAccountCommand>
{
    public DeactivateAccountCommandValidator()
    {
        RuleFor(x => x.AccountId)
            .NotEmpty()
            .WithMessage("Account ID is required.");
    }
}
