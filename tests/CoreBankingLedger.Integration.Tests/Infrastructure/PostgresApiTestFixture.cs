using System.Text.Json;
using System.Text.Json.Serialization;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Seeding;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CoreBankingLedger.Integration.Tests.Infrastructure;

[CollectionDefinition(PostgresApiTestFixture.CollectionName)]
public sealed class PostgresE2ECollection : ICollectionFixture<PostgresApiTestFixture>
{
}

public sealed class PostgresApiTestFixture : IAsyncLifetime
{
    public const string CollectionName = "PostgresE2E";

    public static readonly JsonSerializerOptions ApiJsonOptions = CreateApiJsonOptions();

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .Build();

    private CustomWebApplicationFactory? _factory;

    public string ConnectionString { get; private set; } = string.Empty;

    public int SeededSystemAccountCount { get; private set; }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        ConnectionString = _container.GetConnectionString();
        _factory = new CustomWebApplicationFactory(ConnectionString);

        // Force host creation so Program.cs validates DI scopes and build-time registrations eagerly.
        _ = _factory.Services;

        await using var scope = CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();
        await dbContext.Database.MigrateAsync();

        var seeder = scope.ServiceProvider.GetRequiredService<SystemAccountSeeder>();
        SeededSystemAccountCount = await seeder.SeedAsync();
    }

    public HttpClient CreateClient()
    {
        EnsureInitialized();

        return _factory!.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }

    public AsyncServiceScope CreateScope()
    {
        EnsureInitialized();
        return _factory!.Services.CreateAsyncScope();
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
            _factory = null;
        }

        NpgsqlConnection.ClearAllPools();
        await _container.DisposeAsync();
    }

    private void EnsureInitialized()
    {
        if (_factory is null)
        {
            throw new InvalidOperationException("PostgresApiTestFixture has not been initialized.");
        }
    }

    private static JsonSerializerOptions CreateApiJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class CustomWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Development);
            builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            builder.ConfigureLogging(logging =>
            {
                logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
                logging.AddFilter("Microsoft.AspNetCore.HttpsPolicy.HttpsRedirectionMiddleware", LogLevel.Error);
            });
        }
    }
}
