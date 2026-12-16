using CoreBankingLedger.Application.Common.Behaviors;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Validation;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CoreBankingLedger.Application.Tests;

public class DependencyInjectionTests
{
    [Fact]
    public void AddApplication_WhenServicesIsNull_ShouldThrowArgumentNullException()
    {
        IServiceCollection services = null!;

        var act = () => services.AddApplication();

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void AddApplication_ShouldRegisterMediatRValidationBehaviorAndAccountNumberGeneratorWithStrictValidation()
    {
        var services = new ServiceCollection();

        var returned = services.AddApplication();
        AddInfrastructureMocks(services);

        returned.Should().BeSameAs(services);

        services.Should().Contain(d =>
            d.ServiceType == typeof(IPipelineBehavior<,>)
            && d.ImplementationType == typeof(ValidationBehavior<,>));

        services.Should().Contain(d =>
            d.ServiceType == typeof(IAccountNumberGenerator)
            && d.ImplementationType == typeof(AccountNumberGenerator)
            && d.Lifetime == ServiceLifetime.Singleton);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        var sender = sp.GetRequiredService<ISender>();
        var mediator = sp.GetRequiredService<IMediator>();
        var generator = sp.GetRequiredService<IAccountNumberGenerator>();
        var auditAccessor = sp.GetRequiredService<IAuditContextAccessor>();
        var behaviors = sp.GetServices<IPipelineBehavior<SampleCreateEntryCommand, Result<Guid>>>().ToList();

        sender.Should().NotBeNull();
        mediator.Should().NotBeNull();
        generator.Should().BeOfType<AccountNumberGenerator>();
        auditAccessor.Should().BeSameAs(NullAuditContextAccessor.Instance);
        behaviors.Should().ContainSingle(b => b is ValidationBehavior<SampleCreateEntryCommand, Result<Guid>>);
    }

    [Fact]
    public async Task EndToEndPipeline_WhenCommandIsInvalid_ShouldShortCircuitAndNotInvokeHandler()
    {
        var tracker = new HandlerInvocationTracker();
        var services = CreateServicesWithTestHandlers(tracker);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new SampleCreateEntryCommand(
            Amount: 10.123m,
            Currency: (Currency)999,
            Reference: "   "));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.Failed");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().NotBeNull();
        result.Error.ValidationErrors!.Should().ContainKeys(
            nameof(SampleCreateEntryCommand.Amount),
            nameof(SampleCreateEntryCommand.Currency),
            nameof(SampleCreateEntryCommand.Reference));

        tracker.InvocationCount.Should().Be(0);
    }

    [Fact]
    public async Task EndToEndPipeline_WhenCommandIsValid_ShouldPassValidationAndInvokeHandler()
    {
        var tracker = new HandlerInvocationTracker();
        var services = CreateServicesWithTestHandlers(tracker);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new SampleCreateEntryCommand(
            Amount: 125.50m,
            Currency: Currency.USD,
            Reference: "TXN-PIPELINE-001"));

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBe(Guid.Empty);
        tracker.InvocationCount.Should().Be(1);
    }

    [Fact]
    public async Task EndToEndPipeline_ForVoidCommandAndQuery_ShouldExecuteHandlersAndValidateThroughPipeline()
    {
        var tracker = new HandlerInvocationTracker();
        var services = CreateServicesWithTestHandlers(tracker);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var invalidVoidResult = await sender.Send(new SampleVoidCommand(string.Empty));
        invalidVoidResult.IsFailure.Should().BeTrue();
        invalidVoidResult.Error.Type.Should().Be(ErrorType.Validation);
        tracker.InvocationCount.Should().Be(0);

        var validVoidResult = await sender.Send(new SampleVoidCommand("REF-VOID-001"));
        validVoidResult.IsSuccess.Should().BeTrue();
        tracker.InvocationCount.Should().Be(1);

        var queryResult = await sender.Send(new SampleBalanceQuery("ACC-001"));
        queryResult.IsSuccess.Should().BeTrue();
        queryResult.Value.Should().Be(500.00m);
    }

    private static ServiceCollection CreateServicesWithTestHandlers(HandlerInvocationTracker tracker)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        AddInfrastructureMocks(services);
        services.AddSingleton(tracker);

        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(DependencyInjectionTests).Assembly));
        services.AddValidatorsFromAssembly(typeof(DependencyInjectionTests).Assembly, includeInternalTypes: true);

        return services;
    }

    private static void AddInfrastructureMocks(IServiceCollection services)
    {
        services.AddScoped(_ => Mock.Of<IAccountRepository>());
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => Mock.Of<IUnitOfWork>());
    }

    private sealed class HandlerInvocationTracker
    {
        public int InvocationCount { get; private set; }

        public void RecordInvocation() => InvocationCount++;
    }

    private sealed record SampleCreateEntryCommand(
        decimal Amount,
        Currency Currency,
        string Reference) : ICommand<Guid>;

    private sealed class SampleCreateEntryCommandValidator : AbstractValidator<SampleCreateEntryCommand>
    {
        public SampleCreateEntryCommandValidator()
        {
            RuleFor(x => x.Amount).MustBeValidMonetaryAmount();
            RuleFor(x => x.Currency).MustBeValidCurrency();
            RuleFor(x => x.Reference).MustBeValidReference();
        }
    }

    private sealed class SampleCreateEntryCommandHandler
        : ICommandHandler<SampleCreateEntryCommand, Guid>
    {
        private readonly HandlerInvocationTracker _tracker;

        public SampleCreateEntryCommandHandler(HandlerInvocationTracker tracker)
        {
            _tracker = tracker;
        }

        public Task<Result<Guid>> Handle(
            SampleCreateEntryCommand request,
            CancellationToken cancellationToken)
        {
            _tracker.RecordInvocation();
            return Task.FromResult(Result.Success(Guid.NewGuid()));
        }
    }

    private sealed record SampleVoidCommand(string Reference) : ICommand;

    private sealed class SampleVoidCommandValidator : AbstractValidator<SampleVoidCommand>
    {
        public SampleVoidCommandValidator()
        {
            RuleFor(x => x.Reference).MustBeValidReference();
        }
    }

    private sealed class SampleVoidCommandHandler : ICommandHandler<SampleVoidCommand>
    {
        private readonly HandlerInvocationTracker _tracker;

        public SampleVoidCommandHandler(HandlerInvocationTracker tracker)
        {
            _tracker = tracker;
        }

        public Task<Result> Handle(SampleVoidCommand request, CancellationToken cancellationToken)
        {
            _tracker.RecordInvocation();
            return Task.FromResult(Result.Success());
        }
    }

    private sealed record SampleBalanceQuery(string AccountNumber) : IQuery<decimal>;

    private sealed class SampleBalanceQueryHandler : IQueryHandler<SampleBalanceQuery, decimal>
    {
        public Task<Result<decimal>> Handle(SampleBalanceQuery request, CancellationToken cancellationToken)
        {
            return Task.FromResult(Result.Success(500.00m));
        }
    }
}
