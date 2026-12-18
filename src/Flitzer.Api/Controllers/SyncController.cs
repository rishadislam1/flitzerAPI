using Flitzer.Application;
using Microsoft.AspNetCore.Mvc;

namespace Flitzer.Api.Controllers;

[Route("api/v1/workspaces/{workspaceId:guid}")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
public class SyncController(SyncService sync, WorkspaceNotifier notifier) : ApiController
{
    /// <summary>What changed after the cursor, including deletions.</summary>
    [HttpGet("sync")]
    public Task<PullResponse> Pull(Guid workspaceId, long since, CancellationToken ct) =>
        sync.PullAsync(UserId, workspaceId, since, ct);

    /// <summary>Each change is applied, refused, or answered with the version that is in the way.</summary>
    [HttpPost("sync"), RequestSizeLimit(4 * 1024 * 1024)]
    public async Task<PushResponse> Push(Guid workspaceId, PushRequest request, CancellationToken ct)
    {
        var response = await sync.PushAsync(UserId, workspaceId, request, ct);
        if (response.Results.Any(r => r.Status == ChangeStatus.Applied))
        {
            await notifier.ChangedAsync(workspaceId);
        }

        return response;
    }

    [HttpGet("items/{itemId:guid}/versions")]
    public Task<List<VersionResponse>> Versions(Guid workspaceId, Guid itemId, CancellationToken ct) =>
        sync.VersionsAsync(UserId, workspaceId, itemId, ct);

    [HttpGet("activity")]
    public Task<List<ActivityResponse>> Activity(Guid workspaceId, DateTimeOffset? before, CancellationToken ct) =>
        sync.ActivityAsync(UserId, workspaceId, before, ct);
}
