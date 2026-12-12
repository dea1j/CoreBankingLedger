using System.Text.RegularExpressions;
using CoreBankingLedger.Application.Common.Validation;
using FluentValidation;

namespace CoreBankingLedger.Application.Features.Accounts.CreateAccount;

public sealed partial class CreateAccountCommandValidator : AbstractValidator<CreateAccountCommand>
{
    public const int MaxAccountNumberLength = 50;

    public CreateAccountCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("User ID is required.");

        RuleFor(x => x.Currency)
            .MustBeValidCurrency();

        When(x => x.AccountNumber is not null, () =>
        {
            RuleFor(x => x.AccountNumber!)
                .Must(value => !string.IsNullOrWhiteSpace(value))
                .WithMessage("Account number cannot be empty or whitespace when provided.");

            RuleFor(x => x.AccountNumber!)
                .Must(value => value.Trim().Length <= MaxAccountNumberLength)
                .WithMessage($"Account number must not exceed {MaxAccountNumberLength} characters.")
                .Must(value => AccountNumberPattern().IsMatch(value.Trim()))
                .WithMessage("Account number may only contain alphanumeric characters and hyphens.")
                .When(x => !string.IsNullOrWhiteSpace(x.AccountNumber));
        });
    }

    [GeneratedRegex("^[A-Za-z0-9\\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AccountNumberPattern();
}
