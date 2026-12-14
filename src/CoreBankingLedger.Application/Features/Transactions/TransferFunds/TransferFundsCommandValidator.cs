using CoreBankingLedger.Application.Common.Validation;
using FluentValidation;

namespace CoreBankingLedger.Application.Features.Transactions.TransferFunds;

public sealed class TransferFundsCommandValidator : AbstractValidator<TransferFundsCommand>
{
    public TransferFundsCommandValidator()
    {
        RuleFor(x => x.SourceAccountId)
            .NotEmpty()
            .WithMessage("Source account ID is required.");

        RuleFor(x => x.DestinationAccountId)
            .NotEmpty()
            .WithMessage("Destination account ID is required.")
            .NotEqual(x => x.SourceAccountId)
            .WithMessage("Source and destination accounts must be different.")
            .When(
                x => x.SourceAccountId != Guid.Empty && x.DestinationAccountId != Guid.Empty,
                ApplyConditionTo.CurrentValidator);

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
