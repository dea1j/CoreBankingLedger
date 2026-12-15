using CoreBankingLedger.API.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CoreBankingLedger.API.Filters;

/// <summary>
/// Ensures MVC <see cref="ObjectResult"/> responses carrying <see cref="ProblemDetails"/>
/// always emit the RFC 7807 <c>application/problem+json</c> media type even when controllers
/// declare <see cref="ProducesAttribute"/> for <c>application/json</c>.
/// </summary>
public sealed class ProblemDetailsContentTypeFilter : IResultFilter, IOrderedFilter
{
    public int Order => int.MaxValue;

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: ProblemDetails } objectResult)
        {
            objectResult.ContentTypes.Clear();
            objectResult.ContentTypes.Add(ResultExtensions.ProblemJsonContentType);
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
