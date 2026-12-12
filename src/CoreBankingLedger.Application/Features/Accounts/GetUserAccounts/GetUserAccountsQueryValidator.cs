using FluentValidation;

namespace CoreBankingLedger.Application.Features.Accounts.GetUserAccounts;

public sealed class GetUserAccountsQueryValidator : AbstractValidator<GetUserAccountsQuery>
{
    public GetUserAccountsQueryValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("User ID is required.");
    }
}
