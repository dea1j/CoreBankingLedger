using System.Collections.ObjectModel;
using System.Reflection;
using CoreBankingLedger.Application.Common.Results;
using FluentValidation;
using FluentValidation.Results;
using MediatR;

namespace CoreBankingLedger.Application.Common.Behaviors;

public sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public const string ValidationErrorCode = "Validation.Failed";
    public const string ValidationErrorMessage = "One or more validation errors occurred.";

    private static readonly Func<Error, TResponse>? FailureFactory = CreateFailureFactory();

    private readonly IReadOnlyCollection<IValidator<TRequest>> _validators;

    public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators)
    {
        ArgumentNullException.ThrowIfNull(validators);

        _validators = validators as IReadOnlyCollection<IValidator<TRequest>> ?? validators.ToArray();
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        if (_validators.Count == 0)
        {
            return await next();
        }

        var failures = new List<ValidationFailure>();

        foreach (var validator in _validators)
        {
            var context = new ValidationContext<TRequest>(request);
            var validationResult = await validator.ValidateAsync(context, cancellationToken);

            foreach (var failure in validationResult.Errors)
            {
                if (failure is not null)
                {
                    failures.Add(failure);
                }
            }
        }

        if (failures.Count == 0)
        {
            return await next();
        }

        var groupedErrors = failures
            .GroupBy(failure => failure.PropertyName ?? string.Empty)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(failure => failure.ErrorMessage)
                    .Distinct()
                    .ToArray());

        var validationError = Error.Validation(
            ValidationErrorCode,
            ValidationErrorMessage,
            new ReadOnlyDictionary<string, string[]>(groupedErrors));

        if (FailureFactory is not null)
        {
            return FailureFactory(validationError);
        }

        throw new ValidationException(failures);
    }

    private static Func<Error, TResponse>? CreateFailureFactory()
    {
        if (typeof(TResponse) == typeof(Result))
        {
            return static error => (TResponse)(object)Result.Failure(error);
        }

        if (typeof(TResponse).IsGenericType
            && typeof(TResponse).GetGenericTypeDefinition() == typeof(Result<>))
        {
            var valueType = typeof(TResponse).GetGenericArguments()[0];
            var failureMethod = typeof(Result)
                .GetMethod(
                    nameof(Result.Failure),
                    genericParameterCount: 1,
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(Error) },
                    modifiers: null)!
                .MakeGenericMethod(valueType);

            return failureMethod.CreateDelegate<Func<Error, TResponse>>();
        }

        return null;
    }
}
