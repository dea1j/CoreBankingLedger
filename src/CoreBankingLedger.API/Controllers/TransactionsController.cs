using System.Text.Json;
using CoreBankingLedger.API.Contracts.Transactions;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.API.Security;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.GetTransactionById;
using CoreBankingLedger.Application.Features.Transactions.GetTransactionByReference;
using CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;
using CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;
using CoreBankingLedger.Application.Features.Transactions.TransferFunds;
using CoreBankingLedger.Application.Features.Transactions.ReverseTransaction;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CoreBankingLedger.API.Controllers;


[ApiController]
[Route("api/v1/transactions")]
[Produces("application/json")]
public sealed class TransactionsController : ControllerBase
{
    public const string IdempotencyKeyHeaderName = "Idempotency-Key";

    private readonly ISender _sender;

    public TransactionsController(ISender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        _sender = sender;
    }

[HttpPost("deposits")]
    [Authorize(Policy = LedgerPolicies.Write)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> Deposit(
        [FromBody] DepositRequest request,
        [FromHeader(Name = IdempotencyKeyHeaderName)] string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveReference(idempotencyKey, request.Reference, out var reference, out var errorResult))
        {
            return errorResult!;
        }

        var command = new ProcessDepositCommand(
            request.AccountId,
            request.Amount,
            request.Currency,
            reference,
            request.Description,
            SerializeMetadata(request.Metadata));

        var result = await _sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? CreatedAtAction(nameof(GetByReference), new { reference = result.Value.Reference }, result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpPost("withdrawals")]
    [Authorize(Policy = LedgerPolicies.Write)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> Withdraw(
        [FromBody] WithdrawalRequest request,
        [FromHeader(Name = IdempotencyKeyHeaderName)] string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveReference(idempotencyKey, request.Reference, out var reference, out var errorResult))
        {
            return errorResult!;
        }

        var command = new ProcessWithdrawalCommand(
            request.AccountId,
            request.Amount,
            request.Currency,
            reference,
            request.Description,
            SerializeMetadata(request.Metadata));

        var result = await _sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? CreatedAtAction(nameof(GetByReference), new { reference = result.Value.Reference }, result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpPost("transfers")]
    [Authorize(Policy = LedgerPolicies.Write)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> Transfer(
        [FromBody] TransferRequest request,
        [FromHeader(Name = IdempotencyKeyHeaderName)] string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveReference(idempotencyKey, request.Reference, out var reference, out var errorResult))
        {
            return errorResult!;
        }

        var command = new TransferFundsCommand(
            request.SourceAccountId,
            request.DestinationAccountId,
            request.Amount,
            request.Currency,
            reference,
            request.Description,
            SerializeMetadata(request.Metadata));

        var result = await _sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? CreatedAtAction(nameof(GetByReference), new { reference = result.Value.Reference }, result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpPost("{transactionId:guid}/reversals")]
    [Authorize(Policy = LedgerPolicies.Write)]
    [EnableRateLimiting(RateLimitingOptions.WritePolicyName)]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Reverse(
    Guid transactionId,
    [FromBody] ReverseTransactionRequest request,
    [FromHeader(Name = IdempotencyKeyHeaderName)] string? idempotencyKey = null,
    CancellationToken cancellationToken = default)
    {
        if (!TryResolveReference(
            idempotencyKey,
            request.Reference,
            out var reference,
            out var errorResult))
        {
            return errorResult!;
        }

        var command = new ReverseTransactionCommand(
            transactionId,
            reference,
            request.Description);

        var result = await _sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? CreatedAtAction(
                nameof(GetByReference),
                new { reference = result.Value.Reference },
                result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpGet("by-id/{id:guid}")]
    [Authorize(Policy = LedgerPolicies.Read)]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetTransactionByIdQuery(id), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    [HttpGet("{reference}")]
    [Authorize(Policy = LedgerPolicies.Read)]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ResultExtensions.ProblemJsonContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ResultExtensions.ProblemJsonContentType)]
    public async Task<IActionResult> GetByReference(
        string reference,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetTransactionByReferenceQuery(reference), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemActionResult(HttpContext);
    }

    private bool TryResolveReference(
        string? idempotencyKey,
        string? bodyReference,
        out string reference,
        out IActionResult? errorResult)
    {
        var hasHeader = !string.IsNullOrWhiteSpace(idempotencyKey);
        var hasBody = !string.IsNullOrWhiteSpace(bodyReference);

        if (hasHeader && hasBody)
        {
            var trimmedHeader = idempotencyKey!.Trim();
            var trimmedBody = bodyReference!.Trim();

            if (!string.Equals(trimmedHeader, trimmedBody, StringComparison.Ordinal))
            {
                var problemDetails = Error.Validation(
                        "Request.ReferenceMismatch",
                        "The Idempotency-Key header does not match the request body Reference.")
                    .ToProblemDetails(HttpContext);

                reference = string.Empty;
                errorResult = new ObjectResult(problemDetails)
                {
                    StatusCode = problemDetails.Status,
                    ContentTypes = { ResultExtensions.ProblemJsonContentType }
                };
                return false;
            }

            reference = trimmedHeader;
            errorResult = null;
            return true;
        }

        reference = hasHeader
            ? idempotencyKey!.Trim()
            : (bodyReference?.Trim() ?? string.Empty);
        errorResult = null;
        return true;
    }

    private static string? SerializeMetadata(JsonElement? metadata)
    {
        if (!metadata.HasValue ||
            metadata.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return metadata.Value.GetRawText();
    }
}
