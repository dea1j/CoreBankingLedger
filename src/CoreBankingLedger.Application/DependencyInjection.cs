using CoreBankingLedger.Application.Common.Behaviors;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Telemetry;
using CoreBankingLedger.Application.Features.Accounts;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CoreBankingLedger.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var assembly = typeof(DependencyInjection).Assembly;

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });

        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        services.AddSingleton<IAccountNumberGenerator, AccountNumberGenerator>();
        services.AddSingleton<ILedgerMetrics, LedgerMetrics>();

        return services;
    }
}
