using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CoreBankingLedger.API.Controllers;
using CoreBankingLedger.API.Security;
using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Accounts.ActivateAccount;
using CoreBankingLedger.Application.Features.Accounts.CreateAccount;
using CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;
using CoreBankingLedger.Application.Features.Accounts.GetAccountById;
using CoreBankingLedger.Application.Features.Accounts.GetAccountByNumber;
using CoreBankingLedger.Application.Features.Accounts.GetUserAccounts;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;
using CoreBankingLedger.Application.Features.Transactions.GetTransactionById;
using CoreBankingLedger.Application.Features.Transactions.GetTransactionByReference;
using CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;
using CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;
using CoreBankingLedger.Application.Features.Transactions.TransferFunds;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Infrastructure.Persistence.Seeding;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CoreBankingLedger.Integration.Tests.Api;

public class ApiControllersTests
{
    private static readonly TestJwtTokenGenerator TokenGenerator = new();

    #region Constructor Guards

    [Fact]
    public void Controllers_WhenSenderIsNull_ShouldThrowArgumentNullException()
    {
        var actAccounts = () => new AccountsController(null!);
        var actTransactions = () => new TransactionsController(null!);

        actAccounts.Should().Throw<ArgumentNullException>();
        actTransactions.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region AccountsController Tests

    [Fact]
    public async Task CreateAccount_WhenValid_ShouldReturn201CreatedWithLocationAndStringEnums()
    {
        var userId = Guid.NewGuid();
        var account = CreateSampleAccountDto(userId: userId, currency: Currency.USD, accountNumber: "ACC-USD-0001");
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(account)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        const string payload = """
            {
              "userId": "__USER_ID__",
              "currency": "USD",
              "accountNumber": "ACC-USD-0001"
            }
            """;

        using var content = new StringContent(
            payload.Replace("__USER_ID__", userId.ToString(), StringComparison.Ordinal),
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/v1/accounts", content);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        response.Headers.Location!.AbsolutePath.Should().Be($"/api/v1/accounts/{account.Id}");

        var sentCommand = sender.LastRequest.Should().BeOfType<CreateAccountCommand>().Subject;
        sentCommand.UserId.Should().Be(userId);
        sentCommand.Currency.Should().Be(Currency.USD);
        sentCommand.AccountNumber.Should().Be("ACC-USD-0001");

        using var doc = await ParseJsonAsync(response);
        var root = doc.RootElement;
        root.GetProperty("id").GetGuid().Should().Be(account.Id);
        root.GetProperty("userId").GetGuid().Should().Be(userId);
        root.GetProperty("accountNumber").GetString().Should().Be("ACC-USD-0001");
        root.GetProperty("currency").GetString().Should().Be("USD");
        root.GetProperty("type").GetString().Should().Be("Customer");
        root.GetProperty("isActive").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task CreateAccount_WhenValidationFails_ShouldReturn400ProblemDetailsWithErrors()
    {
        var validationErrors = new ReadOnlyDictionary<string, string[]>(
            new Dictionary<string, string[]>
            {
                ["UserId"] = ["UserId is required."]
            });

        var failure = Result.Failure<AccountDto>(
            Error.Validation("Validation.Failed", "One or more validation errors occurred.", validationErrors));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsJsonAsync("/api/v1/accounts", new
        {
            userId = Guid.Empty,
            currency = "USD"
        });

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.BadRequest,
            expectedTitle: "Validation failed",
            expectedErrorCode: "Validation.Failed",
            expectedInstance: "/api/v1/accounts",
            expectedErrorsKey: "UserId");
    }

    [Fact]
    public async Task CreateAccount_WhenDuplicateAccountNumber_ShouldReturn409ProblemDetails()
    {
        var failure = Result.Failure<AccountDto>(
            Error.Conflict("Account.DuplicateAccountNumber", "Account number already exists."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsJsonAsync("/api/v1/accounts", new
        {
            userId = Guid.NewGuid(),
            currency = "USD",
            accountNumber = "ACC-DUP-001"
        });

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.Conflict,
            expectedTitle: "Conflict",
            expectedErrorCode: "Account.DuplicateAccountNumber",
            expectedInstance: "/api/v1/accounts");
    }

    [Fact]
    public async Task GetAccountById_WhenFound_ShouldReturn200Ok()
    {
        var account = CreateSampleAccountDto(currency: Currency.EUR);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(account)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/accounts/{account.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetAccountByIdQuery>().Subject;
        sentQuery.AccountId.Should().Be(account.Id);

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("id").GetGuid().Should().Be(account.Id);
        doc.RootElement.GetProperty("currency").GetString().Should().Be("EUR");
        doc.RootElement.GetProperty("type").GetString().Should().Be("Customer");
    }

    [Fact]
    public async Task GetAccountById_WhenNotFound_ShouldReturn404ProblemDetails()
    {
        var accountId = Guid.NewGuid();
        var failure = Result.Failure<AccountDto>(
            Error.NotFound("Account.NotFound", $"Account '{accountId}' was not found."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/accounts/{accountId}");

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.NotFound,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Account.NotFound",
            expectedInstance: $"/api/v1/accounts/{accountId}");
    }

    [Fact]
    public async Task GetAccountByNumber_WhenFound_ShouldReturn200Ok()
    {
        var account = CreateSampleAccountDto(accountNumber: "ACC-GBP-0042", currency: Currency.GBP);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(account)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync("/api/v1/accounts/by-number/ACC-GBP-0042");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetAccountByNumberQuery>().Subject;
        sentQuery.AccountNumber.Should().Be("ACC-GBP-0042");

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("accountNumber").GetString().Should().Be("ACC-GBP-0042");
        doc.RootElement.GetProperty("currency").GetString().Should().Be("GBP");
    }

    [Fact]
    public async Task GetAccountByNumber_WhenNotFound_ShouldReturn404ProblemDetails()
    {
        var failure = Result.Failure<AccountDto>(
            Error.NotFound("Account.NotFound", "Account 'ACC-MISSING' was not found."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync("/api/v1/accounts/by-number/ACC-MISSING");

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.NotFound,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Account.NotFound",
            expectedInstance: "/api/v1/accounts/by-number/ACC-MISSING");
    }

    [Fact]
    public async Task GetUserAccounts_WhenFound_ShouldReturn200OkWithAccountsList()
    {
        var userId = Guid.NewGuid();
        IReadOnlyList<AccountDto> accounts =
        [
            CreateSampleAccountDto(userId: userId, currency: Currency.USD, accountNumber: "ACC-USD-01"),
            CreateSampleAccountDto(userId: userId, currency: Currency.NGN, accountNumber: "ACC-NGN-02")
        ];
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(accounts)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/accounts/by-user/{userId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetUserAccountsQuery>().Subject;
        sentQuery.UserId.Should().Be(userId);

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetArrayLength().Should().Be(2);
        doc.RootElement[0].GetProperty("currency").GetString().Should().Be("USD");
        doc.RootElement[1].GetProperty("currency").GetString().Should().Be("NGN");
    }

    [Fact]
    public async Task GetAccountStatement_WithQueryParameters_ShouldForwardParametersAndReturn200Ok()
    {
        var accountId = Guid.NewGuid();
        var fromUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 1, 31, 23, 59, 59, DateTimeKind.Utc);
        var statement = new AccountStatementDto(
            AccountId: accountId,
            AccountNumber: "ACC-USD-0001",
            Currency: Currency.USD,
            CurrentBalance: 250.00m,
            OpeningBalance: 100.00m,
            ClosingBalance: 250.00m,
            NextSequenceNumber: 42L,
            PageSize: 25,
            Entries:
            [
                new LedgerEntryDto(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    accountId,
                    150.00m,
                    250.00m,
                    42L,
                    new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc))
            ]);

        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(statement)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var url = $"/api/v1/accounts/{accountId}/statement"
            + $"?fromUtc={Uri.EscapeDataString(fromUtc.ToString("O"))}"
            + $"&toUtc={Uri.EscapeDataString(toUtc.ToString("O"))}"
            + "&afterSequenceNumber=10&pageSize=25";

        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetAccountStatementQuery>().Subject;
        sentQuery.AccountId.Should().Be(accountId);
        sentQuery.FromUtc.Should().Be(fromUtc);
        sentQuery.ToUtc.Should().Be(toUtc);
        sentQuery.AfterSequenceNumber.Should().Be(10L);
        sentQuery.PageSize.Should().Be(25);

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("accountId").GetGuid().Should().Be(accountId);
        doc.RootElement.GetProperty("currency").GetString().Should().Be("USD");
        doc.RootElement.GetProperty("nextSequenceNumber").GetInt64().Should().Be(42L);
        doc.RootElement.GetProperty("entries").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task GetAccountStatement_WithDefaultQueryParameters_ShouldUseDefaultPageSize50()
    {
        var accountId = Guid.NewGuid();
        var statement = new AccountStatementDto(
            accountId,
            "ACC-USD-0001",
            Currency.USD,
            0m,
            0m,
            0m,
            null,
            50,
            Array.Empty<LedgerEntryDto>());

        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(statement)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/accounts/{accountId}/statement");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetAccountStatementQuery>().Subject;
        sentQuery.AccountId.Should().Be(accountId);
        sentQuery.FromUtc.Should().BeNull();
        sentQuery.ToUtc.Should().BeNull();
        sentQuery.AfterSequenceNumber.Should().BeNull();
        sentQuery.PageSize.Should().Be(50);
    }

    [Fact]
    public async Task GetAccountStatement_WhenAccountNotFound_ShouldReturn404ProblemDetails()
    {
        var accountId = Guid.NewGuid();
        var failure = Result.Failure<AccountStatementDto>(
            Error.NotFound("Account.NotFound", "Account was not found."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/accounts/{accountId}/statement");

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.NotFound,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Account.NotFound",
            expectedInstance: $"/api/v1/accounts/{accountId}/statement");
    }

    [Fact]
    public async Task DeactivateAccount_WhenValid_ShouldReturn200Ok()
    {
        var account = CreateSampleAccountDto(isActive: false);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(account)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsync($"/api/v1/accounts/{account.Id}/deactivate", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentCommand = sender.LastRequest.Should().BeOfType<DeactivateAccountCommand>().Subject;
        sentCommand.AccountId.Should().Be(account.Id);

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("isActive").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task DeactivateAccount_WhenBusinessRuleViolated_ShouldReturn422ProblemDetails()
    {
        var accountId = Guid.NewGuid();
        var failure = Result.Failure<AccountDto>(
            Error.BusinessRule("Account.SystemAccountImmutable", "System GL accounts cannot be deactivated."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsync($"/api/v1/accounts/{accountId}/deactivate", null);

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.UnprocessableEntity,
            expectedTitle: "Unprocessable entity",
            expectedErrorCode: "Account.SystemAccountImmutable",
            expectedInstance: $"/api/v1/accounts/{accountId}/deactivate");
    }

    [Fact]
    public async Task ActivateAccount_WhenValid_ShouldReturn200Ok()
    {
        var account = CreateSampleAccountDto(isActive: true);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(account)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsync($"/api/v1/accounts/{account.Id}/activate", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentCommand = sender.LastRequest.Should().BeOfType<ActivateAccountCommand>().Subject;
        sentCommand.AccountId.Should().Be(account.Id);

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("isActive").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ActivateAccount_WhenNotFound_ShouldReturn404ProblemDetails()
    {
        var accountId = Guid.NewGuid();
        var failure = Result.Failure<AccountDto>(
            Error.NotFound("Account.NotFound", "Account was not found."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsync($"/api/v1/accounts/{accountId}/activate", null);

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.NotFound,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Account.NotFound",
            expectedInstance: $"/api/v1/accounts/{accountId}/activate");
    }

    #endregion

    #region TransactionsController Tests

    [Fact]
    public async Task Deposit_WithIdempotencyKeyHeaderAndMetadata_ShouldReturn201CreatedAndForwardRawJsonMetadata()
    {
        var accountId = Guid.NewGuid();
        var tx = CreateSampleTransactionDto(
            reference: "DEP-2026-0001",
            type: TransactionType.Deposit,
            amount: 500.25m,
            currency: Currency.USD,
            metadata: "{\"channel\":\"branch\",\"teller\":\"T-01\"}");

        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/deposits");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "  DEP-2026-0001  ");
        request.Content = JsonContent.Create(new
        {
            accountId,
            amount = 500.25m,
            currency = "USD",
            description = "Branch deposit",
            metadata = new { channel = "branch", teller = "T-01" }
        });

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        response.Headers.Location!.AbsolutePath.Should().Be("/api/v1/transactions/DEP-2026-0001");

        var sentCommand = sender.LastRequest.Should().BeOfType<ProcessDepositCommand>().Subject;
        sentCommand.AccountId.Should().Be(accountId);
        sentCommand.Amount.Should().Be(500.25m);
        sentCommand.Currency.Should().Be(Currency.USD);
        sentCommand.Reference.Should().Be("DEP-2026-0001");
        sentCommand.Description.Should().Be("Branch deposit");
        sentCommand.Metadata.Should().NotBeNullOrWhiteSpace();
        using (var metaDoc = JsonDocument.Parse(sentCommand.Metadata!))
        {
            metaDoc.RootElement.GetProperty("channel").GetString().Should().Be("branch");
            metaDoc.RootElement.GetProperty("teller").GetString().Should().Be("T-01");
        }

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("reference").GetString().Should().Be("DEP-2026-0001");
        doc.RootElement.GetProperty("type").GetString().Should().Be("Deposit");
        doc.RootElement.GetProperty("currency").GetString().Should().Be("USD");
    }

    [Fact]
    public async Task Deposit_WithMatchingIdempotencyKeyHeaderAndBodyReference_ShouldReturn201Created()
    {
        var accountId = Guid.NewGuid();
        var tx = CreateSampleTransactionDto(reference: "DEP-MATCH-01", type: TransactionType.Deposit);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/deposits");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, " DEP-MATCH-01 ");
        request.Content = JsonContent.Create(new
        {
            accountId,
            amount = 100.00m,
            currency = "USD",
            reference = "DEP-MATCH-01"
        });

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var sentCommand = sender.LastRequest.Should().BeOfType<ProcessDepositCommand>().Subject;
        sentCommand.Reference.Should().Be("DEP-MATCH-01");
        sentCommand.Metadata.Should().BeNull();
    }

    [Fact]
    public async Task Deposit_WithBodyReferenceOnlyAndNullMetadata_ShouldPassReferenceAndNullMetadata()
    {
        var accountId = Guid.NewGuid();
        var tx = CreateSampleTransactionDto(reference: "DEP-BODY-ONLY", type: TransactionType.Deposit);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.PostAsJsonAsync("/api/v1/transactions/deposits", new
        {
            accountId,
            amount = 75.00m,
            currency = "USD",
            reference = "  DEP-BODY-ONLY  ",
            metadata = (object?)null
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var sentCommand = sender.LastRequest.Should().BeOfType<ProcessDepositCommand>().Subject;
        sentCommand.Reference.Should().Be("DEP-BODY-ONLY");
        sentCommand.Metadata.Should().BeNull();
    }

    [Fact]
    public async Task Deposit_WhenIdempotencyKeyDiffersFromBodyReference_ShouldReturn400ProblemDetailsWithoutCallingSender()
    {
        var sender = new StubSender((_, _) => throw new InvalidOperationException("Sender should not be called."));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/deposits");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "DEP-HEADER-01");
        request.Content = JsonContent.Create(new
        {
            accountId = Guid.NewGuid(),
            amount = 100.00m,
            currency = "USD",
            reference = "DEP-BODY-02"
        });

        var response = await client.SendAsync(request);

        sender.CallCount.Should().Be(0);
        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.BadRequest,
            expectedTitle: "Validation failed",
            expectedErrorCode: "Request.ReferenceMismatch",
            expectedInstance: "/api/v1/transactions/deposits");
    }

    [Fact]
    public async Task Withdraw_WithIdempotencyKeyHeader_ShouldReturn201CreatedWithLocation()
    {
        var accountId = Guid.NewGuid();
        var tx = CreateSampleTransactionDto(
            reference: "WDR-2026-0001",
            type: TransactionType.Withdrawal,
            amount: 120.00m,
            currency: Currency.EUR);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/withdrawals");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "WDR-2026-0001");
        request.Content = JsonContent.Create(new
        {
            accountId,
            amount = 120.00m,
            currency = "EUR",
            description = "ATM cash",
            metadata = new { terminal = "ATM-09" }
        });

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        response.Headers.Location!.AbsolutePath.Should().Be("/api/v1/transactions/WDR-2026-0001");

        var sentCommand = sender.LastRequest.Should().BeOfType<ProcessWithdrawalCommand>().Subject;
        sentCommand.AccountId.Should().Be(accountId);
        sentCommand.Amount.Should().Be(120.00m);
        sentCommand.Currency.Should().Be(Currency.EUR);
        sentCommand.Reference.Should().Be("WDR-2026-0001");
        sentCommand.Metadata.Should().Contain("ATM-09");

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("type").GetString().Should().Be("Withdrawal");
        doc.RootElement.GetProperty("currency").GetString().Should().Be("EUR");
    }

    [Fact]
    public async Task Withdraw_WhenIdempotencyKeyDiffersFromBodyReference_ShouldReturn400ProblemDetails()
    {
        var sender = new StubSender((_, _) => throw new InvalidOperationException("Sender should not be called."));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/withdrawals");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "WDR-A");
        request.Content = JsonContent.Create(new
        {
            accountId = Guid.NewGuid(),
            amount = 50.00m,
            currency = "USD",
            reference = "WDR-B"
        });

        var response = await client.SendAsync(request);

        sender.CallCount.Should().Be(0);
        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.BadRequest,
            expectedTitle: "Validation failed",
            expectedErrorCode: "Request.ReferenceMismatch",
            expectedInstance: "/api/v1/transactions/withdrawals");
    }

    [Fact]
    public async Task Withdraw_WhenInsufficientFunds_ShouldReturn422ProblemDetails()
    {
        var failure = Result.Failure<TransactionDto>(
            Error.BusinessRule("Transaction.InsufficientFunds", "Account has insufficient funds."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/withdrawals");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "WDR-INSUFF-01");
        request.Content = JsonContent.Create(new
        {
            accountId = Guid.NewGuid(),
            amount = 9999.00m,
            currency = "USD"
        });

        var response = await client.SendAsync(request);

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.UnprocessableEntity,
            expectedTitle: "Unprocessable entity",
            expectedErrorCode: "Transaction.InsufficientFunds",
            expectedInstance: "/api/v1/transactions/withdrawals");
    }

    [Fact]
    public async Task Transfer_WithIdempotencyKeyHeader_ShouldReturn201CreatedAndForwardCommand()
    {
        var sourceAccountId = Guid.NewGuid();
        var destinationAccountId = Guid.NewGuid();
        var tx = CreateSampleTransactionDto(
            reference: "TRF-2026-0001",
            type: TransactionType.Transfer,
            amount: 250.50m,
            currency: Currency.GBP);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/transfers");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "TRF-2026-0001");
        request.Content = JsonContent.Create(new
        {
            sourceAccountId,
            destinationAccountId,
            amount = 250.50m,
            currency = "GBP",
            description = "Invoice settlement",
            metadata = new { invoiceId = "INV-1001" }
        });

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        response.Headers.Location!.AbsolutePath.Should().Be("/api/v1/transactions/TRF-2026-0001");

        var sentCommand = sender.LastRequest.Should().BeOfType<TransferFundsCommand>().Subject;
        sentCommand.SourceAccountId.Should().Be(sourceAccountId);
        sentCommand.DestinationAccountId.Should().Be(destinationAccountId);
        sentCommand.Amount.Should().Be(250.50m);
        sentCommand.Currency.Should().Be(Currency.GBP);
        sentCommand.Reference.Should().Be("TRF-2026-0001");
        sentCommand.Description.Should().Be("Invoice settlement");
        sentCommand.Metadata.Should().Contain("INV-1001");

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("type").GetString().Should().Be("Transfer");
        doc.RootElement.GetProperty("currency").GetString().Should().Be("GBP");
    }

    [Fact]
    public async Task Transfer_WhenIdempotencyKeyDiffersFromBodyReference_ShouldReturn400ProblemDetails()
    {
        var sender = new StubSender((_, _) => throw new InvalidOperationException("Sender should not be called."));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/transfers");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "TRF-HEADER");
        request.Content = JsonContent.Create(new
        {
            sourceAccountId = Guid.NewGuid(),
            destinationAccountId = Guid.NewGuid(),
            amount = 10.00m,
            currency = "USD",
            reference = "TRF-BODY"
        });

        var response = await client.SendAsync(request);

        sender.CallCount.Should().Be(0);
        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.BadRequest,
            expectedTitle: "Validation failed",
            expectedErrorCode: "Request.ReferenceMismatch",
            expectedInstance: "/api/v1/transactions/transfers");
    }

    [Fact]
    public async Task Transfer_WhenConcurrencyConflict_ShouldReturn409ProblemDetails()
    {
        var failure = Result.Failure<TransactionDto>(
            Error.Conflict("Transaction.ConcurrencyConflict", "Concurrent modification detected."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transactions/transfers");
        request.Headers.Add(TransactionsController.IdempotencyKeyHeaderName, "TRF-CONFLICT-01");
        request.Content = JsonContent.Create(new
        {
            sourceAccountId = Guid.NewGuid(),
            destinationAccountId = Guid.NewGuid(),
            amount = 100.00m,
            currency = "USD"
        });

        var response = await client.SendAsync(request);

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.Conflict,
            expectedTitle: "Conflict",
            expectedErrorCode: "Transaction.ConcurrencyConflict",
            expectedInstance: "/api/v1/transactions/transfers");
    }

    [Fact]
    public async Task GetTransactionById_WhenFound_ShouldReturn200Ok()
    {
        var tx = CreateSampleTransactionDto(reference: "TRF-BY-ID-01", type: TransactionType.Transfer);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/transactions/by-id/{tx.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetTransactionByIdQuery>().Subject;
        sentQuery.TransactionId.Should().Be(tx.Id);

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("id").GetGuid().Should().Be(tx.Id);
        doc.RootElement.GetProperty("reference").GetString().Should().Be("TRF-BY-ID-01");
        doc.RootElement.GetProperty("type").GetString().Should().Be("Transfer");
    }

    [Fact]
    public async Task GetTransactionById_WhenNotFound_ShouldReturn404ProblemDetails()
    {
        var transactionId = Guid.NewGuid();
        var failure = Result.Failure<TransactionDto>(
            Error.NotFound("Transaction.NotFound", "Transaction was not found."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/transactions/by-id/{transactionId}");

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.NotFound,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Transaction.NotFound",
            expectedInstance: $"/api/v1/transactions/by-id/{transactionId}");
    }

    [Fact]
    public async Task GetTransactionByReference_WhenFound_ShouldReturn200Ok()
    {
        var tx = CreateSampleTransactionDto(reference: "DEP-LOOKUP-01", type: TransactionType.Deposit);
        var sender = new StubSender((_, _) => Task.FromResult<object?>(Result.Success(tx)));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync("/api/v1/transactions/DEP-LOOKUP-01");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var sentQuery = sender.LastRequest.Should().BeOfType<GetTransactionByReferenceQuery>().Subject;
        sentQuery.Reference.Should().Be("DEP-LOOKUP-01");

        using var doc = await ParseJsonAsync(response);
        doc.RootElement.GetProperty("reference").GetString().Should().Be("DEP-LOOKUP-01");
        doc.RootElement.GetProperty("type").GetString().Should().Be("Deposit");
    }

    [Fact]
    public async Task GetTransactionByReference_WhenNotFound_ShouldReturn404ProblemDetails()
    {
        var failure = Result.Failure<TransactionDto>(
            Error.NotFound("Transaction.NotFound", "Transaction 'MISSING-REF' was not found."));
        var sender = new StubSender((_, _) => Task.FromResult<object?>(failure));

        using var factory = CreateFactory(sender);
        using var client = CreateClient(factory);

        var response = await client.GetAsync("/api/v1/transactions/MISSING-REF");

        await AssertProblemDetailsAsync(
            response,
            HttpStatusCode.NotFound,
            expectedTitle: "Resource not found",
            expectedErrorCode: "Transaction.NotFound",
            expectedInstance: "/api/v1/transactions/MISSING-REF");
    }

    #endregion

    #region Swagger OpenAPI & DI Wiring Tests

    [Fact]
    public async Task SwaggerOpenApiDocument_InDevelopment_ShouldDocumentAccountsAndTransactionsRoutesAndStringEnums()
    {
        var sender = new StubSender((_, _) => Task.FromResult<object?>(null));

        using var factory = CreateFactory(sender, Environments.Development);
        using var client = CreateClient(factory);

        var response = await client.GetAsync("/swagger/v1/swagger.json");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");

        using var doc = await ParseJsonAsync(response);
        var root = doc.RootElement;

        var info = root.GetProperty("info");
        info.GetProperty("title").GetString().Should().Be("CoreBankingLedger API");
        info.GetProperty("version").GetString().Should().Be("v1");
        info.GetProperty("description").GetString().Should().Contain("Idempotency-Key");

        var paths = root.GetProperty("paths");
        var documentedPaths = paths.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        documentedPaths.Should().Contain(
        [
            "/api/v1/accounts",
            "/api/v1/accounts/{id}",
            "/api/v1/accounts/by-number/{accountNumber}",
            "/api/v1/accounts/by-user/{userId}",
            "/api/v1/accounts/{id}/statement",
            "/api/v1/accounts/{id}/deactivate",
            "/api/v1/accounts/{id}/activate",
            "/api/v1/transactions/deposits",
            "/api/v1/transactions/withdrawals",
            "/api/v1/transactions/transfers",
            "/api/v1/transactions/by-id/{id}",
            "/api/v1/transactions/{reference}"
        ]);

        var schemas = root.GetProperty("components").GetProperty("schemas");
        var currencySchema = schemas.GetProperty("Currency");
        currencySchema.GetProperty("type").GetString().Should().Be("string");
        currencySchema.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).Should().Contain("USD");

        var transactionTypeSchema = schemas.GetProperty("TransactionType");
        transactionTypeSchema.GetProperty("type").GetString().Should().Be("string");
        transactionTypeSchema.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).Should().Contain("Deposit");

        var securitySchemes = root.GetProperty("components").GetProperty("securitySchemes");
        var bearerScheme = securitySchemes.GetProperty(JwtBearerDefaults.AuthenticationScheme);
        bearerScheme.GetProperty("type").GetString().Should().Be("http");
        bearerScheme.GetProperty("scheme").GetString().Should().Be(JwtBearerDefaults.AuthenticationScheme);
        bearerScheme.GetProperty("bearerFormat").GetString().Should().Be("JWT");
    }

    [Fact]
    public void ProgramDi_WhenDefaultConnectionConfigured_ShouldWireInfrastructureAndSystemAccountSeederWithFullValidation()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.UseSetting(
                    "ConnectionStrings:DefaultConnection",
                    "Host=localhost;Port=5432;Database=corebanking_di_validation");
            });

        using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider;

        provider.GetRequiredService<ISender>().Should().NotBeNull();
        provider.GetRequiredService<IAccountRepository>().Should().NotBeNull();
        provider.GetRequiredService<ITransactionRepository>().Should().NotBeNull();
        provider.GetRequiredService<ILedgerEntryRepository>().Should().NotBeNull();
        provider.GetRequiredService<IUnitOfWork>().Should().NotBeNull();
        provider.GetRequiredService<SystemAccountSeeder>().Should().NotBeNull();
        provider.GetRequiredService<IAuditContextAccessor>().Should().BeOfType<HttpAuditContextAccessor>();
    }

    #endregion

    #region Helpers

    private static WebApplicationFactory<Program> CreateFactory(
        StubSender sender,
        string? environment = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment ?? Environments.Production);
                builder.UseSetting("Authentication:Jwt:Issuer", TokenGenerator.Issuer);
                builder.UseSetting("Authentication:Jwt:Audience", TokenGenerator.Audience);
                builder.UseSetting("Authentication:Jwt:SigningKey", TokenGenerator.SigningKey);
                builder.UseSetting("RateLimiting:Enabled", "true");
                builder.UseSetting("RateLimiting:PermitLimit", "10000");
                builder.UseSetting("RateLimiting:WindowSeconds", "60");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISender>();
                    services.AddSingleton<ISender>(sender);
                });
            });
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            JwtBearerDefaults.AuthenticationScheme,
            TokenGenerator.CreateFullAccessToken("controller-test-actor"));

        return client;
    }

    private static async Task<JsonDocument> ParseJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotBeNullOrWhiteSpace();
        return JsonDocument.Parse(body);
    }

    private static async Task AssertProblemDetailsAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedTitle,
        string expectedErrorCode,
        string expectedInstance,
        string? expectedErrorsKey = null)
    {
        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var doc = await ParseJsonAsync(response);
        var root = doc.RootElement;
        root.GetProperty("status").GetInt32().Should().Be((int)expectedStatus);
        root.GetProperty("title").GetString().Should().Be(expectedTitle);
        root.GetProperty("errorCode").GetString().Should().Be(expectedErrorCode);
        root.GetProperty("instance").GetString().Should().Be(expectedInstance);
        root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("type").GetString().Should().StartWith("https://tools.ietf.org/html/rfc9110#section-");

        if (expectedErrorsKey is not null)
        {
            root.TryGetProperty("errors", out var errorsElement).Should().BeTrue();
            errorsElement.TryGetProperty(expectedErrorsKey, out _).Should().BeTrue();
        }
    }

    private static AccountDto CreateSampleAccountDto(
        Guid? id = null,
        Guid? userId = null,
        string accountNumber = "ACC-USD-100001",
        Currency currency = Currency.USD,
        AccountType type = AccountType.Customer,
        decimal currentBalance = 100.00m,
        bool isActive = true)
    {
        var now = new DateTime(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc);
        return new AccountDto(
            id ?? Guid.NewGuid(),
            userId ?? Guid.NewGuid(),
            accountNumber,
            currency,
            type,
            currentBalance,
            isActive,
            now,
            now);
    }

    private static TransactionDto CreateSampleTransactionDto(
        Guid? id = null,
        string reference = "TX-2026-0001",
        TransactionType type = TransactionType.Deposit,
        decimal amount = 100.00m,
        Currency currency = Currency.USD,
        string? description = "Sample transaction",
        string? metadata = null)
    {
        var txId = id ?? Guid.NewGuid();
        var now = new DateTime(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc);
        return new TransactionDto(
            txId,
            reference,
            type,
            amount,
            currency,
            description,
            metadata,
            now,
            now,
            [
                new LedgerEntryDto(Guid.NewGuid(), txId, Guid.NewGuid(), -amount, 0m, 1L, now),
                new LedgerEntryDto(Guid.NewGuid(), txId, Guid.NewGuid(), amount, amount, 2L, now)
            ]);
    }

    private sealed class StubSender(Func<object, CancellationToken, Task<object?>> handler) : ISender
    {
        public int CallCount { get; private set; }
        public object? LastRequest { get; private set; }

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;
            var result = await handler(request, cancellationToken);
            return (TResponse)result!;
        }

        public async Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest
        {
            CallCount++;
            LastRequest = request;
            await handler(request, cancellationToken);
        }

        public Task<object?> Send(object request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;
            return handler(request, cancellationToken);
        }

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(
            IStreamRequest<TResponse> request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(
            object request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    #endregion
}
