using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Flitzer.Api;

/// <summary>
/// Turns every failure into an RFC 9457 problem. Only messages written for the caller leave the
/// server; anything unexpected is logged and answered with a bare 500.
/// </summary>
public class ProblemHandling(IProblemDetailsService problems, ILogger<ProblemHandling> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (status, code, detail) = exception switch
        {
            DomainException domain => (Status(domain), domain.Code, domain.Message),
            DbUpdateConcurrencyException => Stale(),
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } } =>
                (StatusCodes.Status409Conflict, "already_exists", "That already exists."),
            BadHttpRequestException bad => (bad.StatusCode, "bad_request", "The request could not be read."),
            _ => (StatusCodes.Status500InternalServerError, "server_error", "Something went wrong."),
        };

        if (status >= StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled error");
        }

        context.Response.StatusCode = status;
        var problem = new ProblemDetails { Status = status, Detail = detail };
        problem.Extensions["code"] = code;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
    }

    private static int Status(DomainException exception) => exception switch
    {
        InvalidInputException => StatusCodes.Status400BadRequest,
        UnauthorizedException => StatusCodes.Status401Unauthorized,
        ForbiddenException => StatusCodes.Status403Forbidden,
        NotFoundException => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status409Conflict,
    };

    private static (int, string, string) Stale()
    {
        var stale = SharedItemService.Stale();
        return (StatusCodes.Status409Conflict, stale.Code, stale.Message);
    }
}
