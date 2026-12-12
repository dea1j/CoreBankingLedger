using FluentValidation;

namespace CoreBankingLedger.Application.Features.Accounts.GetAccountByNumber;

public sealed class GetAccountByNumberQueryValidator : AbstractValidator<GetAccountByNumberQuery>
{
    public const int MaxAccountNumberLength = 50;

    public GetAccountByNumberQueryValidator()
    {
        RuleFor(x => x.AccountNumber)
            .NotEmpty()
            .WithMessage("Account number is required.")
            .Must(value => value.Trim().Length <= MaxAccountNumberLength)
            .WithMessage($"Account number must not exceed {MaxAccountNumberLength} characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.AccountNumber), ApplyConditionTo.CurrentValidator);
    }
}
