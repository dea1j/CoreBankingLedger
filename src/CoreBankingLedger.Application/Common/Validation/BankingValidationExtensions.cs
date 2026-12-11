using CoreBankingLedger.Domain.Enums;
using FluentValidation;

namespace CoreBankingLedger.Application.Common.Validation;

public static class BankingValidationExtensions
{
    public const int MaxReferenceLength = 100;

    public static IRuleBuilderOptions<T, decimal> MustBeValidMonetaryAmount<T>(
        this IRuleBuilder<T, decimal> ruleBuilder)
    {
        ArgumentNullException.ThrowIfNull(ruleBuilder);

        return ruleBuilder
            .GreaterThan(0m)
            .WithMessage("Amount must be greater than zero.")
            .Must(HasAtMostTwoDecimalPlaces)
            .WithMessage("Amount must have at most 2 decimal places.");
    }

    public static IRuleBuilderOptions<T, Currency> MustBeValidCurrency<T>(
        this IRuleBuilder<T, Currency> ruleBuilder)
    {
        ArgumentNullException.ThrowIfNull(ruleBuilder);

        return ruleBuilder
            .IsInEnum()
            .WithMessage("Currency must be a valid supported currency.");
    }

    public static IRuleBuilderOptions<T, string> MustBeValidReference<T>(
        this IRuleBuilder<T, string> ruleBuilder)
    {
        ArgumentNullException.ThrowIfNull(ruleBuilder);

        return ruleBuilder
            .NotEmpty()
            .WithMessage("Reference is required.")
            .MaximumLength(MaxReferenceLength)
            .WithMessage($"Reference must not exceed {MaxReferenceLength} characters.");
    }

    private static bool HasAtMostTwoDecimalPlaces(decimal amount) =>
        decimal.Round(amount, 2) == amount;
}
