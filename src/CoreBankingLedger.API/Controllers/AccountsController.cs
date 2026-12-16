using CoreBankingLedger.API.Contracts.Accounts;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.API.Security;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Accounts.ActivateAccount;
using CoreBankingLedger.Application.Features.Accounts.CreateAccount;
using CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;
using CoreBankingLedger.Application.Features.Accounts.GetAccountById;
using CoreBankingLedger.Application.Features.Accounts.GetAccountByNumber;
using CoreBankingLedger.Application.Features.Accounts.GetUserAccounts;
using CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CoreBankingLedger.API.Controllers;

[ApiController]
[Route("api/v1/accounts")]
[Produces("application/json")]
public sealed class AccountsController : ControllerBase
{
    private readonly ISender _sender;

    public AccountsController(ISender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        _sender = sender;
    }

    [HttpPost]
    [Authorize(Policy = LedgerPolicies.Write)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> Create(
        [FromBody] CreateAccountRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateAccountCommand(
            request.UserId,
            request.Currency,
            request.AccountNumber);

        var result = await _sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { id = result.Value.Id }, result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = LedgerPolicies.Read)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetAccountByIdQuery(id), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpGet("by-number/{accountNumber}")]
    [Authorize(Policy = LedgerPolicies.Read)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> GetByNumber(
        string accountNumber,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetAccountByNumberQuery(accountNumber), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpGet("by-user/{userId:guid}")]
    [Authorize(Policy = LedgerPolicies.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<AccountDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> GetByUser(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetUserAccountsQuery(userId), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpGet("{id:guid}/statement")]
    [Authorize(Policy = LedgerPolicies.Read)]
    [ProducesResponseType(typeof(AccountStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> GetStatement(
        Guid id,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] long? afterSequenceNumber = null,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var query = new GetAccountStatementQuery(
            id,
            fromUtc,
            toUtc,
            afterSequenceNumber,
            pageSize);

        var result = await _sender.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = LedgerPolicies.Admin)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> Deactivate(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new DeactivateAccountCommand(id), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpPost("{id:guid}/activate")]
    [Authorize(Policy = LedgerPolicies.Admin)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(AccountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> Activate(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new ActivateAccountCommand(id), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }
}
