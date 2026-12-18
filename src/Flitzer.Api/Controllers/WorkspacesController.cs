using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Flitzer.Api.Controllers;

[Route("api/v1/workspaces")]
[ServiceFilter<NotifyMembers>]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
public class WorkspacesController(
    WorkspaceService workspaces,
    MemberService members,
    WorkspaceAccess access,
    Audit audit) : ApiController
{
    [HttpGet]
    public Task<List<WorkspaceResponse>> List(CancellationToken ct) => workspaces.ListAsync(UserId, ct);

    [HttpGet("{id:guid}")]
    public Task<WorkspaceResponse> Get(Guid id, CancellationToken ct) => workspaces.GetAsync(UserId, id, ct);

    [HttpPost]
    [ProducesResponseType<WorkspaceResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateWorkspaceRequest request, CancellationToken ct)
    {
        var created = await workspaces.CreateAsync(UserId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}/settings")]
    public Task<WorkspaceResponse> UpdateSettings(Guid id, WorkspaceSettingsRequest request, CancellationToken ct) =>
        workspaces.UpdateSettingsAsync(UserId, id, request, ct);

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await workspaces.DeleteAsync(UserId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/transfer-ownership")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> TransferOwnership(Guid id, TransferOwnershipRequest request, CancellationToken ct)
    {
        await members.TransferOwnershipAsync(UserId, id, request.UserId!.Value, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/members")]
    public Task<List<MemberResponse>> Members(Guid id, CancellationToken ct) => members.ListAsync(UserId, id, ct);

    [HttpPut("{id:guid}/members/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangeRole(Guid id, Guid userId, ChangeRoleRequest request, CancellationToken ct)
    {
        await members.ChangeRoleAsync(UserId, id, userId, request.Role!.Value, ct);
        return NoContent();
    }

    /// <summary>Removes a member, or with your own id, leaves the workspace.</summary>
    [HttpDelete("{id:guid}/members/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveMember(Guid id, Guid userId, CancellationToken ct)
    {
        await members.RemoveAsync(UserId, id, userId, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/invitations")]
    public Task<List<InvitationResponse>> Invitations(Guid id, CancellationToken ct) =>
        members.InvitationsAsync(UserId, id, ct);

    [HttpPost("{id:guid}/invitations"), EnableRateLimiting(RateLimits.Invitations)]
    [ProducesResponseType<CreatedInvitationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Invite(Guid id, InviteRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await members.InviteAsync(UserId, id, request, ct));

    [HttpDelete("{id:guid}/invitations/{invitationId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeInvitation(Guid id, Guid invitationId, CancellationToken ct)
    {
        await members.RevokeAsync(UserId, id, invitationId, ct);
        return NoContent();
    }

    /// <summary>For the owner: what happened in the workspace, newest first.</summary>
    [HttpGet("{id:guid}/audit")]
    public async Task<List<AuditEventResponse>> AuditLog(Guid id, Guid? before, CancellationToken ct)
    {
        await access.RequireAsync(UserId, id, Permission.ViewAudit, ct);
        return await audit.ForWorkspaceAsync(id, before, ct);
    }
}
