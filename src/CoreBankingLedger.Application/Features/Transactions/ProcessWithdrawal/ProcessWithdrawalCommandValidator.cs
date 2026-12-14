using CoreBankingLedger.Application.Common.Validation;
using FluentValidation;

namespace CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;

public sealed class ProcessWithdrawalCommandValidator : AbstractValidator<ProcessWithdrawalCommand>
{
    public ProcessWithdrawalCommandValidator()
    {
        RuleFor(x => x.AccountId)
            .NotEmpty()
            .WithMessage("Account ID is required.");

        RuleFor(x => x.Amount)
            .MustBeValidMonetaryAmount();

        RuleFor(x => x.Currency)
            .MustBeValidCurrency();

        RuleFor(x => x.Reference)
            .NotEmpty()
            .WithMessage("Reference is required.")
            .Must(value => value.Trim().Length <= BankingValidationExtensions.MaxReferenceLength)
            .WithMessage($"Reference must not exceed {BankingValidationExtensions.MaxReferenceLength} characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.Reference), ApplyConditionTo.CurrentValidator);

        When(x => x.Description is not null, () =>
        {
            RuleFor(x => x.Description!)
                .MaximumLength(TransactionValidationHelpers.MaxDescriptionLength)
                .WithMessage($"Description must not exceed {TransactionValidationHelpers.MaxDescriptionLength} characters.");
        });

        When(x => x.Metadata is not null, () =>
        {
            RuleFor(x => x.Metadata!)
                .Must(TransactionValidationHelpers.IsValidJson)
                .WithMessage("Metadata must be a valid JSON string.");
        });
    }
}
