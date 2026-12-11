using CoreBankingLedger.Application.Common.Results;
using MediatR;

namespace CoreBankingLedger.Application.Common.Messaging;

public interface IQueryHandler<in TQuery, TResponse> : IRequestHandler<TQuery, Result<TResponse>>
    where TQuery : IQuery<TResponse>
{
}
