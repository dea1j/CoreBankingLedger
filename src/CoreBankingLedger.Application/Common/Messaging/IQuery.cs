using CoreBankingLedger.Application.Common.Results;
using MediatR;

namespace CoreBankingLedger.Application.Common.Messaging;

public interface IQuery<TResponse> : IRequest<Result<TResponse>>
{
}
