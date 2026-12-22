using LedgerFlow.Core.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace LedgerFlow.Api.Middleware;

public sealed class LedgerExceptionHandler : IExceptionHandler
{
    private readonly ILogger<LedgerExceptionHandler> _logger;

    public LedgerExceptionHandler(ILogger<LedgerExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not LedgerException ledger)
        {
            _logger.LogError(exception, "Unhandled exception");
            return false;
        }

        var status = ledger.Kind switch
        {
            LedgerErrorKind.NotFound => StatusCodes.Status404NotFound,
            LedgerErrorKind.Conflict => StatusCodes.Status409Conflict,
            LedgerErrorKind.Validation => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status400BadRequest
        };

        var problem = new ProblemDetails
        {
            Status = status,
            Title = ledger.Kind switch
            {
                LedgerErrorKind.NotFound => "Not Found",
                LedgerErrorKind.Conflict => "Conflict",
                LedgerErrorKind.Validation => "Unprocessable Entity",
                _ => "Bad Request"
            },
            Detail = ledger.Message,
            Type = $"https://ledgerflow.local/errors/{ledger.Code}",
            Instance = httpContext.Request.Path
        };
        problem.Extensions["code"] = ledger.Code;

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
