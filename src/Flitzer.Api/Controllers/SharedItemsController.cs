using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Flitzer.Api.Controllers;

[Route("api/v1/workspaces/{workspaceId:guid}")]
[ServiceFilter<NotifyMembers>]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
public class SharedItemsController(SharedItemService items) : ApiController
{
    [HttpGet("collections")]
    public Task<List<SharedItemResponse>> Collections(Guid workspaceId, CancellationToken ct) =>
        items.ListAsync(UserId, workspaceId, SyncKind.Collection, ct);

    [HttpPost("collections")]
    [ProducesResponseType<SharedItemResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateCollection(Guid workspaceId, CreateSharedItemRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await items.CreateAsync(UserId, workspaceId, SyncKind.Collection, request, ct));

    [HttpPut("collections/{id:guid}")]
    public Task<SharedItemResponse> UpdateCollection(Guid workspaceId, Guid id, UpdateSharedItemRequest request, CancellationToken ct) =>
        items.UpdateAsync(UserId, workspaceId, SyncKind.Collection, id, request, ct);

    [HttpDelete("collections/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteCollection(Guid workspaceId, Guid id, CancellationToken ct)
    {
        await items.DeleteAsync(UserId, workspaceId, SyncKind.Collection, id, ct);
        return NoContent();
    }

    [HttpGet("environments")]
    public Task<List<SharedItemResponse>> Environments(Guid workspaceId, CancellationToken ct) =>
        items.ListAsync(UserId, workspaceId, SyncKind.Environment, ct);

    [HttpPost("environments")]
    [ProducesResponseType<SharedItemResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateEnvironment(Guid workspaceId, CreateSharedItemRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await items.CreateAsync(UserId, workspaceId, SyncKind.Environment, request, ct));

    [HttpPut("environments/{id:guid}")]
    public Task<SharedItemResponse> UpdateEnvironment(Guid workspaceId, Guid id, UpdateSharedItemRequest request, CancellationToken ct) =>
        items.UpdateAsync(UserId, workspaceId, SyncKind.Environment, id, request, ct);

    [HttpDelete("environments/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteEnvironment(Guid workspaceId, Guid id, CancellationToken ct)
    {
        await items.DeleteAsync(UserId, workspaceId, SyncKind.Environment, id, ct);
        return NoContent();
    }
}
