using Microsoft.AspNetCore.Mvc;

namespace Flitzer.Api.Controllers;

[ApiController]
[Produces("application/json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
public abstract class ApiController : ControllerBase
{
    protected Guid UserId => User.UserId();
}
