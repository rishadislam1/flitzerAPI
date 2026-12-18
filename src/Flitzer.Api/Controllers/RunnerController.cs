using System.Security.Cryptography;
using System.Text;
using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Flitzer.Api.Controllers;

/// <summary>
/// What a cloud worker may do: take a run and report it. It authenticates with the runner key and
/// has no user, no database and no other endpoint.
/// </summary>
[ApiController, AllowAnonymous, DisableRateLimiting]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("internal/runner")]
public class RunnerController(RunQueue queue, MonitorOptions options) : ControllerBase
{
    [HttpPost("claim")]
    public async Task<IActionResult> Claim(CancellationToken ct)
    {
        Authenticate();
        return await queue.ClaimAsync(ct) is { } job ? Ok(job) : NoContent();
    }

    [HttpPost("runs/{runId:guid}/result"), RequestSizeLimit(4 * 1024 * 1024)]
    public async Task<IActionResult> Result(Guid runId, RunnerResult result, CancellationToken ct)
    {
        Authenticate();
        await queue.CompleteAsync(runId, result, ct);
        return NoContent();
    }

    private void Authenticate()
    {
        // Without a key there is nothing to find here.
        if (string.IsNullOrWhiteSpace(options.RunnerKey))
        {
            throw new NotFoundException();
        }

        var given = SHA256.HashData(Encoding.UTF8.GetBytes(Request.Headers["X-Runner-Key"].ToString()));
        if (!CryptographicOperations.FixedTimeEquals(given, SHA256.HashData(Encoding.UTF8.GetBytes(options.RunnerKey))))
        {
            throw new UnauthorizedException("invalid_runner_key", "That is not the runner key.");
        }
    }
}
