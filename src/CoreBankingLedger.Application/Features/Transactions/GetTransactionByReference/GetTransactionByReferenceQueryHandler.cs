using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Transactions.GetTransactionByReference;

public sealed class GetTransactionByReferenceQueryHandler : IQueryHandler<GetTransactionByReferenceQuery, TransactionDto>
{
    private readonly ITransactionRepository _transactionRepository;

    public GetTransactionByReferenceQueryHandler(ITransactionRepository transactionRepository)
    {
        ArgumentNullException.ThrowIfNull(transactionRepository);

        _transactionRepository = transactionRepository;
    }

    public async Task<Result<TransactionDto>> Handle(
        GetTransactionByReferenceQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedReference = request.Reference.Trim();
        var transaction = await _transactionRepository.GetByReferenceAsync(normalizedReference, cancellationToken);
        if (transaction is null)
        {
            return TransactionErrors.NotFoundByReference(normalizedReference);
        }

        return Result.Success(TransactionDto.FromEntity(transaction));
    }
}
