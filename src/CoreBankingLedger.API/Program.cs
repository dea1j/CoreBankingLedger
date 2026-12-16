using System.Text.Json.Serialization;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.API.Filters;
using CoreBankingLedger.API.Middleware;
using CoreBankingLedger.API.Observability;
using CoreBankingLedger.API.Security;
using CoreBankingLedger.Application;
using CoreBankingLedger.Infrastructure;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Seeding;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

builder.AddObservability();

// Add services to the container.
builder.Services.AddApplication();
builder.AddLedgerSecurity();

var defaultConnection = builder.Configuration.GetConnectionString("DefaultConnection");
if (!string.IsNullOrWhiteSpace(defaultConnection))
{
    builder.Services.AddInfrastructure(defaultConnection);
    builder.Services.AddScoped<SystemAccountSeeder>();
}
else
{
    // When DefaultConnection is not configured (e.g. test hosts that mock ISender or test middleware),
    // Infrastructure repositories are intentionally not registered, so defer eager build-time handler validation.
    builder.Host.UseDefaultServiceProvider((context, options) =>
    {
        options.ValidateScopes = context.HostingEnvironment.IsDevelopment();
        options.ValidateOnBuild = false;
    });
}

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        if (!context.ProblemDetails.Extensions.ContainsKey(ResultExtensions.TraceIdExtensionKey))
        {
            context.ProblemDetails.Extensions[ResultExtensions.TraceIdExtensionKey] =
                ResultExtensions.ResolveTraceId(context.HttpContext);
        }
    };
});

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services
    .AddControllers(options =>
    {
        options.Filters.Add(new ProblemDetailsContentTypeFilter());
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "CoreBankingLedger API",
        Version = "v1",
        Description = "Double-entry core banking ledger REST API supporting account lifecycle management, "
            + "atomic deposits, withdrawals, peer-to-peer transfers, statements, and idempotent transaction processing via the Idempotency-Key header."
    });

    var bearerScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "Enter a JWT Bearer token (e.g., Bearer {token}).",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = JwtBearerDefaults.AuthenticationScheme,
        BearerFormat = "JWT",
        Reference = new OpenApiReference
        {
            Type = ReferenceType.SecurityScheme,
            Id = JwtBearerDefaults.AuthenticationScheme
        }
    };

    options.AddSecurityDefinition(JwtBearerDefaults.AuthenticationScheme, bearerScheme);
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [bearerScheme] = Array.Empty<string>()
    });
});

var app = builder.Build();

if (!string.IsNullOrWhiteSpace(defaultConnection)
    && app.Configuration.GetValue<bool>("Database:AutoMigrateAndSeed"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();
    await dbContext.Database.MigrateAsync();

    var seeder = scope.ServiceProvider.GetRequiredService<SystemAccountSeeder>();
    await seeder.SeedAsync();
}

// Configure the HTTP request pipeline.
app.UseObservability();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
}

if (!app.Configuration.GetValue<bool>("DisableHttpsRedirection"))
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.UseMiddleware<IdempotencyMiddleware>();

app.MapHealthCheckEndpoints();
app.MapControllers();

app.Run();

public partial class Program { }
