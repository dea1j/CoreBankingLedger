using System.Globalization;
using CoreBankingLedger.Application.Common.Validation;
using CoreBankingLedger.Domain.Enums;
using FluentAssertions;
using FluentValidation;

namespace CoreBankingLedger.Application.Tests.Common.Validation;

public class BankingValidationExtensionsTests
{
    private readonly SampleTransferValidator _validator = new();

    #region MustBeValidMonetaryAmount Tests

    [Theory]
    [InlineData("0.01")]
    [InlineData("1")]
    [InlineData("10.5")]
    [InlineData("10.50")]
    [InlineData("10.500")]
    [InlineData("999999999999.99")]
    public void MustBeValidMonetaryAmount_WhenValid_ShouldPass(string rawAmount)
    {
        var amount = decimal.Parse(rawAmount, CultureInfo.InvariantCulture);
        var model = new SampleTransfer(amount, Currency.USD, "REF-001");

        var result = _validator.Validate(model);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void MustBeValidMonetaryAmount_WhenDecimalMaxValue_ShouldPassWithoutOverflow()
    {
        var model = new SampleTransfer(decimal.MaxValue, Currency.USD, "REF-MAX");

        var result = _validator.Validate(model);

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.01")]
    [InlineData("-100")]
    public void MustBeValidMonetaryAmount_WhenZeroOrNegative_ShouldFail(string rawAmount)
    {
        var amount = decimal.Parse(rawAmount, CultureInfo.InvariantCulture);
        var model = new SampleTransfer(amount, Currency.USD, "REF-003");

        var result = _validator.Validate(model);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e =>
            e.PropertyName == nameof(SampleTransfer.Amount)
            && e.ErrorMessage.Contains("greater than zero"));
    }

    [Theory]
    [InlineData("0.001")]
    [InlineData("10.123")]
    [InlineData("10.1234")]
    public void MustBeValidMonetaryAmount_WhenMoreThanTwoDecimalPlaces_ShouldFail(string rawAmount)
    {
        var amount = decimal.Parse(rawAmount, CultureInfo.InvariantCulture);
        var model = new SampleTransfer(amount, Currency.USD, "REF-004");

        var result = _validator.Validate(model);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e =>
            e.PropertyName == nameof(SampleTransfer.Amount)
            && e.ErrorMessage.Contains("at most 2 decimal places"));
    }

    #endregion

    #region MustBeValidCurrency Tests

    [Theory]
    [InlineData(Currency.USD)]
    [InlineData(Currency.EUR)]
    [InlineData(Currency.GBP)]
    [InlineData(Currency.NGN)]
    public void MustBeValidCurrency_WhenSupportedCurrency_ShouldPass(Currency currency)
    {
        var model = new SampleTransfer(25.00m, currency, "REF-CUR-OK");

        var result = _validator.Validate(model);

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData((Currency)0)]
    [InlineData((Currency)(-1))]
    [InlineData((Currency)999)]
    public void MustBeValidCurrency_WhenUndefinedEnumValue_ShouldFail(Currency currency)
    {
        var model = new SampleTransfer(25.00m, currency, "REF-CUR-BAD");

        var result = _validator.Validate(model);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(SampleTransfer.Currency));
    }

    #endregion

    #region MustBeValidReference Tests

    [Fact]
    public void MustBeValidReference_WhenWithinMaxLength_ShouldPass()
    {
        var exactBoundaryReference = new string('A', BankingValidationExtensions.MaxReferenceLength);
        var model = new SampleTransfer(10.00m, Currency.USD, exactBoundaryReference);

        var result = _validator.Validate(model);

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MustBeValidReference_WhenNullEmptyOrWhitespace_ShouldFail(string? reference)
    {
        var model = new SampleTransfer(10.00m, Currency.USD, reference!);

        var result = _validator.Validate(model);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(SampleTransfer.Reference));
    }

    [Fact]
    public void MustBeValidReference_WhenExceedsMaxLength_ShouldFail()
    {
        var tooLongReference = new string('B', BankingValidationExtensions.MaxReferenceLength + 1);
        var model = new SampleTransfer(10.00m, Currency.USD, tooLongReference);

        var result = _validator.Validate(model);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e =>
            e.PropertyName == nameof(SampleTransfer.Reference)
            && e.ErrorMessage.Contains("100"));
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public void ExtensionMethods_WhenRuleBuilderIsNull_ShouldThrowArgumentNullException()
    {
        IRuleBuilder<SampleTransfer, decimal> nullAmountBuilder = null!;
        IRuleBuilder<SampleTransfer, Currency> nullCurrencyBuilder = null!;
        IRuleBuilder<SampleTransfer, string> nullReferenceBuilder = null!;

        var actAmount = () => nullAmountBuilder.MustBeValidMonetaryAmount();
        var actCurrency = () => nullCurrencyBuilder.MustBeValidCurrency();
        var actReference = () => nullReferenceBuilder.MustBeValidReference();

        actAmount.Should().Throw<ArgumentNullException>();
        actCurrency.Should().Throw<ArgumentNullException>();
        actReference.Should().Throw<ArgumentNullException>();
    }

    #endregion

    private sealed record SampleTransfer(decimal Amount, Currency Currency, string Reference);

    private sealed class SampleTransferValidator : AbstractValidator<SampleTransfer>
    {
        public SampleTransferValidator()
        {
            RuleFor(x => x.Amount).MustBeValidMonetaryAmount();
            RuleFor(x => x.Currency).MustBeValidCurrency();
            RuleFor(x => x.Reference).MustBeValidReference();
        }
    }
}
