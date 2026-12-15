using FluentValidation;

namespace CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;

public sealed class GetAccountStatementQueryValidator : AbstractValidator<GetAccountStatementQuery>
{
    public const int MinPageSize = 1;
    public const int MaxPageSize = 200;

    public GetAccountStatementQueryValidator()
    {
        RuleFor(x => x.AccountId)
            .NotEmpty()
            .WithMessage("Account ID is required.");

        RuleFor(x => x.PageSize)
            .InclusiveBetween(MinPageSize, MaxPageSize)
            .WithMessage($"Page size must be between {MinPageSize} and {MaxPageSize}.");

        RuleFor(x => x.AfterSequenceNumber)
            .GreaterThan(0L)
            .WithMessage("AfterSequenceNumber must be greater than zero.")
            .When(x => x.AfterSequenceNumber.HasValue);

        RuleFor(x => x.FromUtc)
            .Must(d => d!.Value.Kind == DateTimeKind.Utc)
            .WithMessage("FromUtc must be a UTC timestamp.")
            .When(x => x.FromUtc.HasValue);

        RuleFor(x => x.ToUtc)
            .Must(d => d!.Value.Kind == DateTimeKind.Utc)
            .WithMessage("ToUtc must be a UTC timestamp.")
            .When(x => x.ToUtc.HasValue);

        RuleFor(x => x.FromUtc)
            .Must((query, fromUtc) => fromUtc!.Value <= query.ToUtc!.Value)
            .WithMessage("FromUtc must be earlier than or equal to ToUtc.")
            .When(x => x.FromUtc.HasValue && x.ToUtc.HasValue);
    }
}
