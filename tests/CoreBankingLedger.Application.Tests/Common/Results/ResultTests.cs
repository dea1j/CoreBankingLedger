using CoreBankingLedger.Application.Common.Results;
using FluentAssertions;

namespace CoreBankingLedger.Application.Tests.Common.Results;

public class ResultTests
{
    #region Error Tests

    [Fact]
    public void Error_None_ShouldHaveEmptyCodeAndMessageWithNoneType()
    {
        Error.None.Code.Should().BeEmpty();
        Error.None.Message.Should().BeEmpty();
        Error.None.Type.Should().Be(ErrorType.None);
        Error.None.ValidationErrors.Should().BeNull();
    }

    [Fact]
    public void Error_StaticFactories_ShouldPopulateExpectedProperties()
    {
        var validationErrors = new Dictionary<string, string[]>
        {
            ["Amount"] = ["Amount must be greater than zero."]
        };

        var validation = Error.Validation("Validation.Failed", "Validation failed.", validationErrors);
        var validationWithoutDict = Error.Validation("Validation.Custom", "Custom validation error.");
        var notFound = Error.NotFound("Account.NotFound", "Account was not found.");
        var conflict = Error.Conflict("Transaction.Duplicate", "Duplicate transaction reference.");
        var businessRule = Error.BusinessRule("Account.InsufficientFunds", "Insufficient funds.");

        validation.Code.Should().Be("Validation.Failed");
        validation.Message.Should().Be("Validation failed.");
        validation.Type.Should().Be(ErrorType.Validation);
        validation.ValidationErrors.Should().BeSameAs(validationErrors);

        validationWithoutDict.Type.Should().Be(ErrorType.Validation);
        validationWithoutDict.ValidationErrors.Should().BeNull();

        notFound.Code.Should().Be("Account.NotFound");
        notFound.Message.Should().Be("Account was not found.");
        notFound.Type.Should().Be(ErrorType.NotFound);
        notFound.ValidationErrors.Should().BeNull();

        conflict.Code.Should().Be("Transaction.Duplicate");
        conflict.Message.Should().Be("Duplicate transaction reference.");
        conflict.Type.Should().Be(ErrorType.Conflict);
        conflict.ValidationErrors.Should().BeNull();

        businessRule.Code.Should().Be("Account.InsufficientFunds");
        businessRule.Message.Should().Be("Insufficient funds.");
        businessRule.Type.Should().Be(ErrorType.BusinessRule);
        businessRule.ValidationErrors.Should().BeNull();
    }

    [Fact]
    public void Error_RecordValueEquality_ShouldMatchIdenticalErrors()
    {
        var left = Error.NotFound("Account.NotFound", "Missing account.");
        var right = Error.NotFound("Account.NotFound", "Missing account.");
        var different = Error.Conflict("Account.NotFound", "Missing account.");

        left.Should().Be(right);
        left.Should().NotBe(different);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Error_StaticFactories_WhenCodeOrMessageIsBlank_ShouldThrowArgumentException(string? invalid)
    {
        var acts = new Action[]
        {
            () => Error.Validation(invalid!, "Valid message"),
            () => Error.Validation("Valid.Code", invalid!),
            () => Error.NotFound(invalid!, "Valid message"),
            () => Error.NotFound("Valid.Code", invalid!),
            () => Error.Conflict(invalid!, "Valid message"),
            () => Error.Conflict("Valid.Code", invalid!),
            () => Error.BusinessRule(invalid!, "Valid message"),
            () => Error.BusinessRule("Valid.Code", invalid!)
        };

        foreach (var act in acts)
        {
            act.Should().Throw<ArgumentException>();
        }
    }

    #endregion

    #region Non-Generic Result Tests

    [Fact]
    public void Success_ShouldSetIsSuccessTrueAndErrorNone()
    {
        var result = Result.Success();

        result.IsSuccess.Should().BeTrue();
        result.IsFailure.Should().BeFalse();
        result.Error.Should().Be(Error.None);
    }

    [Fact]
    public void Failure_ShouldSetIsFailureTrueAndExposeError()
    {
        var error = Error.BusinessRule("Account.Frozen", "Account is frozen.");

        var result = Result.Failure(error);

        result.IsSuccess.Should().BeFalse();
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(error);
    }

    [Fact]
    public void ImplicitConversion_FromErrorToResult_ShouldCreateFailureResult()
    {
        var error = Error.Conflict("Reference.Duplicate", "Duplicate reference.");

        Result result = error;

        result.IsFailure.Should().BeTrue();
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(error);
    }

    [Fact]
    public void Failure_WhenErrorIsNone_ShouldThrowArgumentException()
    {
        var act = () => Result.Failure(Error.None);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Failure_WhenErrorHasNoneType_ShouldThrowArgumentException()
    {
        var invalidError = new Error("Some.Code", "Some message", ErrorType.None);

        var act = () => Result.Failure(invalidError);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Failure_WhenErrorIsNull_ShouldThrowArgumentNullException()
    {
        var act = () => Result.Failure(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_WhenSuccessWithNonNoneError_ShouldThrowArgumentException()
    {
        var error = Error.NotFound("Account.Missing", "Account not found.");

        var act = () => new TestResult(true, error);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WhenFailureWithNoneError_ShouldThrowArgumentException()
    {
        var act = () => new TestResult(false, Error.None);

        act.Should().Throw<ArgumentException>();
    }

    #endregion

    #region Generic Result<TValue> Tests

    [Fact]
    public void GenericSuccess_ShouldExposeValueAndErrorNone()
    {
        var id = Guid.NewGuid();

        var result = Result.Success(id);

        result.IsSuccess.Should().BeTrue();
        result.IsFailure.Should().BeFalse();
        result.Error.Should().Be(Error.None);
        result.Value.Should().Be(id);
    }

    [Fact]
    public void GenericFailure_ShouldSetErrorAndThrowInvalidOperationExceptionOnValueAccess()
    {
        var error = Error.NotFound("Account.NotFound", "Account was not found.");

        var result = Result.Failure<Guid>(error);

        result.IsSuccess.Should().BeFalse();
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(error);

        var accessValue = () => result.Value;
        accessValue.Should().Throw<InvalidOperationException>()
            .WithMessage("*Account.NotFound*");
    }

    [Fact]
    public void GenericFailure_WhenErrorIsNone_ShouldThrowArgumentException()
    {
        var act = () => Result.Failure<string>(Error.None);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ImplicitConversion_FromValueToGenericResult_ShouldCreateSuccessResult()
    {
        Result<decimal> result = 250.75m;

        result.IsSuccess.Should().BeTrue();
        result.IsFailure.Should().BeFalse();
        result.Error.Should().Be(Error.None);
        result.Value.Should().Be(250.75m);
    }

    [Fact]
    public void ImplicitConversion_FromErrorToGenericResult_ShouldCreateFailureResult()
    {
        var error = Error.BusinessRule("Transfer.SameAccount", "Source and destination accounts must differ.");

        Result<Guid> result = error;

        result.IsFailure.Should().BeTrue();
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(error);

        var accessValue = () => result.Value;
        accessValue.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void GenericFailure_WhenErrorIsNullOrHasNoneType_ShouldThrowExpectedException()
    {
        var nullAct = () => Result.Failure<string>(null!);
        var noneTypeError = new Error("Custom.Code", "Custom message", ErrorType.None);
        var noneTypeAct = () => Result.Failure<string>(noneTypeError);

        nullAct.Should().Throw<ArgumentNullException>();
        noneTypeAct.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ImplicitConversion_FromInvalidErrorToResultOrGenericResult_ShouldThrowArgumentException()
    {
        Action nonGenericAct = () =>
        {
            Result _ = Error.None;
        };

        Action genericAct = () =>
        {
            Result<string> _ = Error.None;
        };

        nonGenericAct.Should().Throw<ArgumentException>();
        genericAct.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ImplicitConversion_FromReferenceValueToGenericResult_ShouldExposeValue()
    {
        Result<string> result = "TXN-OK-001";

        result.IsSuccess.Should().BeTrue();
        result.Error.Should().Be(Error.None);
        result.Value.Should().Be("TXN-OK-001");
    }

    #endregion

    private sealed class TestResult : Result
    {
        public TestResult(bool isSuccess, Error error)
            : base(isSuccess, error)
        {
        }
    }
}
