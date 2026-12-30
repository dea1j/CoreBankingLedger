using CoreBankingLedger.Application.Common.Validation;
using FluentValidation;

namespace CoreBankingLedger.Application.Features.Transactions.ReverseTransaction;

public sealed class ReverseTransactionCommandValidator
    : AbstractValidator<ReverseTransactionCommand>
{
    public ReverseTransactionCommandValidator()
    {
        RuleFor(x => x.TransactionId)
            .NotEmpty();

        RuleFor(x => x.Reference)
            .NotEmpty()
            .MaximumLength(100);

        RuleFor(x => x.Description)
            .MaximumLength(500);
    }
}
