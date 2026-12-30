using CoreBankingLedger.Application.Common.Validation;
using FluentValidation;

namespace CoreBankingLedger.Application.Features.Transactions.ProcessFee;

public sealed class ProcessFeeCommandValidator
    : AbstractValidator<ProcessFeeCommand>
{
    public ProcessFeeCommandValidator()
    {
        RuleFor(x => x.AccountId)
            .NotEmpty();

        RuleFor(x => x.Amount)
            .GreaterThan(0)
            .PrecisionScale(18, 2, true);

        RuleFor(x => x.Reference)
            .NotEmpty()
            .MaximumLength(100);

        RuleFor(x => x.Description)
            .MaximumLength(500);

        RuleFor(x => x.Metadata)
            .MaximumLength(4000);
    }
}
