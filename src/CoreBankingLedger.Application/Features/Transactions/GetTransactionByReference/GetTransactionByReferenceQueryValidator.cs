using CoreBankingLedger.Application.Common.Validation;
using FluentValidation;

namespace CoreBankingLedger.Application.Features.Transactions.GetTransactionByReference;

public sealed class GetTransactionByReferenceQueryValidator : AbstractValidator<GetTransactionByReferenceQuery>
{
    public GetTransactionByReferenceQueryValidator()
    {
        RuleFor(x => x.Reference)
            .NotEmpty()
            .WithMessage("Reference is required.")
            .Must(value => value.Trim().Length <= BankingValidationExtensions.MaxReferenceLength)
            .WithMessage($"Reference must not exceed {BankingValidationExtensions.MaxReferenceLength} characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.Reference), ApplyConditionTo.CurrentValidator);
    }
}
