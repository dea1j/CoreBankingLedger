using CoreBankingLedger.Application.Common.Behaviors;
using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Moq;

namespace CoreBankingLedger.Application.Tests.Common.Behaviors;

public class ValidationBehaviorTests
{
    [Fact]
    public void Constructor_WhenValidatorsIsNull_ShouldThrowArgumentNullException()
    {
        var act = () => new ValidationBehavior<TestCommand, Result>(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task Handle_WhenRequestOrNextIsNull_ShouldThrowArgumentNullException()
    {
        var behavior = new ValidationBehavior<TestCommand, Result>(Array.Empty<IValidator<TestCommand>>());

        var nullRequestAct = async () => await behavior.Handle(null!, () => Task.FromResult(Result.Success()), CancellationToken.None);
        var nullNextAct = async () => await behavior.Handle(new TestCommand("REF-001", 10m), null!, CancellationToken.None);

        await nullRequestAct.Should().ThrowAsync<ArgumentNullException>();
        await nullNextAct.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Handle_WhenNoValidatorsRegistered_ShouldInvokeNextAndReturnResponse()
    {
        var behavior = new ValidationBehavior<TestCommand, Result>(Array.Empty<IValidator<TestCommand>>());
        var nextCalled = false;

        var response = await behavior.Handle(
            new TestCommand("REF-001", 100m),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(Result.Success());
            },
            CancellationToken.None);

        nextCalled.Should().BeTrue();
        response.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenValidationPasses_ShouldInvokeNextAndReturnHandlerResult()
    {
        var behavior = new ValidationBehavior<TestGenericCommand, Result<string>>(
            new IValidator<TestGenericCommand>[] { new TestGenericCommandValidator() });

        var expected = Result.Success("TX-123");
        var nextCalled = false;

        var response = await behavior.Handle(
            new TestGenericCommand("REF-123", 50.25m),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(expected);
            },
            CancellationToken.None);

        nextCalled.Should().BeTrue();
        response.Should().BeSameAs(expected);
        response.IsSuccess.Should().BeTrue();
        response.Value.Should().Be("TX-123");
    }

    [Fact]
    public async Task Handle_ForNonGenericResult_WhenValidationFails_ShouldShortCircuitAndReturnFailureResult()
    {
        var behavior = new ValidationBehavior<TestCommand, Result>(
            new IValidator<TestCommand>[] { new TestCommandValidator() });

        var nextCalled = false;

        var response = await behavior.Handle(
            new TestCommand(string.Empty, -5m),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(Result.Success());
            },
            CancellationToken.None);

        nextCalled.Should().BeFalse();
        response.IsFailure.Should().BeTrue();
        response.Error.Code.Should().Be(ValidationBehavior<TestCommand, Result>.ValidationErrorCode);
        response.Error.Message.Should().Be(ValidationBehavior<TestCommand, Result>.ValidationErrorMessage);
        response.Error.Type.Should().Be(ErrorType.Validation);
        response.Error.ValidationErrors.Should().NotBeNull();
        response.Error.ValidationErrors!.Should().ContainKey(nameof(TestCommand.Reference));
        response.Error.ValidationErrors!.Should().ContainKey(nameof(TestCommand.Amount));
    }

    [Fact]
    public async Task Handle_ForGenericResult_WhenValidationFails_ShouldShortCircuitAndReturnTypedFailureResult()
    {
        var behavior = new ValidationBehavior<TestGenericCommand, Result<string>>(
            new IValidator<TestGenericCommand>[] { new TestGenericCommandValidator() });

        var nextCalled = false;

        var response = await behavior.Handle(
            new TestGenericCommand(string.Empty, 0m),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(Result.Success("should-not-run"));
            },
            CancellationToken.None);

        nextCalled.Should().BeFalse();
        response.Should().BeOfType<Result<string>>();
        response.IsFailure.Should().BeTrue();
        response.Error.Code.Should().Be("Validation.Failed");
        response.Error.Message.Should().Be("One or more validation errors occurred.");
        response.Error.Type.Should().Be(ErrorType.Validation);
        response.Error.ValidationErrors.Should().NotBeNull();
        response.Error.ValidationErrors!.Should().ContainKey(nameof(TestGenericCommand.Reference));
        response.Error.ValidationErrors!.Should().ContainKey(nameof(TestGenericCommand.Amount));

        var accessValue = () => response.Value;
        accessValue.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Handle_WhenMultipleValidatorsFail_ShouldAggregateAndDeduplicateErrorsPerProperty()
    {
        var validator1 = new Mock<IValidator<TestCommand>>();
        var validator2 = new Mock<IValidator<TestCommand>>();

        validator1
            .Setup(v => v.ValidateAsync(It.IsAny<ValidationContext<TestCommand>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationResult(new[]
            {
                new ValidationFailure("Amount", "Amount must be greater than zero."),
                new ValidationFailure("Reference", "Reference is required.")
            }));

        validator2
            .Setup(v => v.ValidateAsync(It.IsAny<ValidationContext<TestCommand>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationResult(new[]
            {
                new ValidationFailure("Amount", "Amount must be greater than zero."),
                new ValidationFailure("Amount", "Amount must not exceed transaction limit."),
                new ValidationFailure("Currency", "Currency is invalid.")
            }));

        var behavior = new ValidationBehavior<TestCommand, Result>(
            new[] { validator1.Object, validator2.Object });

        using var cts = new CancellationTokenSource();
        var nextCalled = false;

        var response = await behavior.Handle(
            new TestCommand(string.Empty, -10m),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(Result.Success());
            },
            cts.Token);

        nextCalled.Should().BeFalse();
        response.IsFailure.Should().BeTrue();
        response.Error.ValidationErrors.Should().NotBeNull();

        var errors = response.Error.ValidationErrors!;
        errors.Should().HaveCount(3);
        errors["Amount"].Should().Equal(
            "Amount must be greater than zero.",
            "Amount must not exceed transaction limit.");
        errors["Reference"].Should().Equal("Reference is required.");
        errors["Currency"].Should().Equal("Currency is invalid.");

        validator1.Verify(
            v => v.ValidateAsync(It.IsAny<ValidationContext<TestCommand>>(), cts.Token),
            Times.Once);
        validator2.Verify(
            v => v.ValidateAsync(It.IsAny<ValidationContext<TestCommand>>(), cts.Token),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WhenMultipleRealAsyncValidatorsRun_ShouldIsolateContextsRunSequentiallyAndAggregateFailures()
    {
        var activeValidators = 0;
        var concurrentOverlapDetected = false;

        var firstValidator = new AsyncCascadeReferenceValidator
        {
            OnEnter = () =>
            {
                if (Interlocked.Increment(ref activeValidators) > 1)
                {
                    concurrentOverlapDetected = true;
                }
            },
            OnExit = () => Interlocked.Decrement(ref activeValidators)
        };

        var secondValidator = new AsyncAmountLimitValidator
        {
            OnEnter = () =>
            {
                if (Interlocked.Increment(ref activeValidators) > 1)
                {
                    concurrentOverlapDetected = true;
                }
            },
            OnExit = () => Interlocked.Decrement(ref activeValidators)
        };

        var behavior = new ValidationBehavior<TestCommand, Result>(
            new IValidator<TestCommand>[] { firstValidator, secondValidator });

        var nextCalled = false;

        var response = await behavior.Handle(
            new TestCommand("BAD-REF", 250_000m),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(Result.Success());
            },
            CancellationToken.None);

        concurrentOverlapDetected.Should().BeFalse();
        nextCalled.Should().BeFalse();
        response.IsFailure.Should().BeTrue();
        response.Error.Type.Should().Be(ErrorType.Validation);
        response.Error.ValidationErrors.Should().NotBeNull();

        var errors = response.Error.ValidationErrors!;
        errors.Should().HaveCount(2);
        errors[nameof(TestCommand.Reference)].Should().Equal("Reference 'BAD-REF' is rejected.");
        errors[nameof(TestCommand.Amount)].Should().Equal("Amount '250000' exceeds limit.");
    }

    [Fact]
    public async Task Handle_ForNonResultResponse_WhenValidationFails_ShouldThrowValidationExceptionAndNotCallNext()
    {
        var behavior = new ValidationBehavior<NonResultRequest, string>(
            new IValidator<NonResultRequest>[] { new NonResultRequestValidator() });

        var nextCalled = false;

        var act = async () => await behavior.Handle(
            new NonResultRequest(string.Empty),
            () =>
            {
                nextCalled = true;
                return Task.FromResult("ok");
            },
            CancellationToken.None);

        var assertion = await act.Should().ThrowAsync<ValidationException>();
        assertion.Which.Errors.Should().ContainSingle(e => e.PropertyName == nameof(NonResultRequest.Name));
        nextCalled.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_ForNonResultResponse_WhenValidationPasses_ShouldInvokeNext()
    {
        var behavior = new ValidationBehavior<NonResultRequest, string>(
            new IValidator<NonResultRequest>[] { new NonResultRequestValidator() });

        var response = await behavior.Handle(
            new NonResultRequest("Valid"),
            () => Task.FromResult("executed"),
            CancellationToken.None);

        response.Should().Be("executed");
    }

    [Fact]
    public async Task Constructor_WhenValidatorsIsLazyEnumerable_ShouldMaterializeOnceAndValidateRequests()
    {
        var enumerationCount = 0;

        IEnumerable<IValidator<TestCommand>> YieldValidators()
        {
            enumerationCount++;
            yield return new TestCommandValidator();
        }

        var behavior = new ValidationBehavior<TestCommand, Result>(YieldValidators());

        enumerationCount.Should().Be(1);

        var firstResponse = await behavior.Handle(
            new TestCommand(string.Empty, 10m),
            () => Task.FromResult(Result.Success()),
            CancellationToken.None);

        var secondResponse = await behavior.Handle(
            new TestCommand("REF-002", 10m),
            () => Task.FromResult(Result.Success()),
            CancellationToken.None);

        enumerationCount.Should().Be(1);
        firstResponse.IsFailure.Should().BeTrue();
        firstResponse.Error.ValidationErrors.Should().ContainKey(nameof(TestCommand.Reference));
        secondResponse.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenValidationFailureHasNullPropertyName_ShouldGroupUnderEmptyKey()
    {
        var validator = new Mock<IValidator<TestCommand>>();
        var failureWithNullProperty = new ValidationFailure(null, "Object-level validation failed.");
        var validationResult = new ValidationResult(new[] { failureWithNullProperty });
        // Simulate a defensive null entry in Errors collection.
        validationResult.Errors.Add(null!);

        validator
            .Setup(v => v.ValidateAsync(It.IsAny<ValidationContext<TestCommand>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(validationResult);

        var behavior = new ValidationBehavior<TestCommand, Result>(new[] { validator.Object });

        var response = await behavior.Handle(
            new TestCommand("REF-001", 10m),
            () => Task.FromResult(Result.Success()),
            CancellationToken.None);

        response.IsFailure.Should().BeTrue();
        response.Error.Type.Should().Be(ErrorType.Validation);
        response.Error.ValidationErrors.Should().NotBeNull();
        response.Error.ValidationErrors!.Should().ContainKey(string.Empty);
        response.Error.ValidationErrors![string.Empty].Should().Equal("Object-level validation failed.");
    }

    public sealed record TestCommand(string Reference, decimal Amount) : ICommand;

    public sealed record TestGenericCommand(string Reference, decimal Amount) : ICommand<string>;

    public sealed record NonResultRequest(string Name) : IRequest<string>;

    private sealed class TestCommandValidator : AbstractValidator<TestCommand>
    {
        public TestCommandValidator()
        {
            RuleFor(x => x.Reference).NotEmpty();
            RuleFor(x => x.Amount).GreaterThan(0m);
        }
    }

    private sealed class TestGenericCommandValidator : AbstractValidator<TestGenericCommand>
    {
        public TestGenericCommandValidator()
        {
            RuleFor(x => x.Reference).NotEmpty();
            RuleFor(x => x.Amount).GreaterThan(0m);
        }
    }

    private sealed class NonResultRequestValidator : AbstractValidator<NonResultRequest>
    {
        public NonResultRequestValidator()
        {
            RuleFor(x => x.Name).NotEmpty();
        }
    }

    private sealed class AsyncCascadeReferenceValidator : AbstractValidator<TestCommand>
    {
        public Action? OnEnter { get; init; }

        public Action? OnExit { get; init; }

        public AsyncCascadeReferenceValidator()
        {
            ClassLevelCascadeMode = CascadeMode.Stop;

            RuleFor(x => x.Reference)
                .MustAsync(async (reference, _) =>
                {
                    OnEnter?.Invoke();
                    try
                    {
                        await Task.Yield();
                        return !reference.StartsWith("BAD", StringComparison.Ordinal);
                    }
                    finally
                    {
                        OnExit?.Invoke();
                    }
                })
                .WithMessage("{PropertyName} '{PropertyValue}' is rejected.");

            RuleFor(x => x.Amount)
                .LessThan(1m)
                .WithMessage("Should not execute due to ClassLevelCascadeMode.Stop.");
        }
    }

    private sealed class AsyncAmountLimitValidator : AbstractValidator<TestCommand>
    {
        public Action? OnEnter { get; init; }

        public Action? OnExit { get; init; }

        public AsyncAmountLimitValidator()
        {
            ClassLevelCascadeMode = CascadeMode.Stop;

            RuleFor(x => x.Amount)
                .MustAsync(async (amount, _) =>
                {
                    OnEnter?.Invoke();
                    try
                    {
                        await Task.Yield();
                        return amount <= 100_000m;
                    }
                    finally
                    {
                        OnExit?.Invoke();
                    }
                })
                .WithMessage("{PropertyName} '{PropertyValue}' exceeds limit.");
        }
    }
}
