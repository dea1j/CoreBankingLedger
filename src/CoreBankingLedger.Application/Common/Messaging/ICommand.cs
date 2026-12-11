using CoreBankingLedger.Application.Common.Results;
using MediatR;

namespace CoreBankingLedger.Application.Common.Messaging;

public interface ICommand : IRequest<Result>
{
}

public interface ICommand<TResponse> : IRequest<Result<TResponse>>
{
}
