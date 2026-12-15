using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Application.Features.Transactions.GetTransactionById;

public sealed class GetTransactionByIdQueryHandler : IQueryHandler<GetTransactionByIdQuery, TransactionDto>
{
    private readonly ITransactionRepository _transactionRepository;

    public GetTransactionByIdQueryHandler(ITransactionRepository transactionRepository)
    {
        ArgumentNullException.ThrowIfNull(transactionRepository);

        _transactionRepository = transactionRepository;
    }

    public async Task<Result<TransactionDto>> Handle(
        GetTransactionByIdQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transaction = await _transactionRepository.GetByIdAsync(request.TransactionId, cancellationToken);
        if (transaction is null)
        {
            return TransactionErrors.NotFoundById(request.TransactionId);
        }

        return Result.Success(TransactionDto.FromEntity(transaction));
    }
}
