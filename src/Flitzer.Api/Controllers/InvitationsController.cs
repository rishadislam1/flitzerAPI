using Flitzer.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Flitzer.Api.Controllers;

[Route("api/v1/invitations")]
public class InvitationsController(MemberService members, WorkspaceService workspaces) : ApiController
{
    /// <summary>Joins the workspace. The account's address must be the invited one.</summary>
    [HttpPost("accept"), EnableRateLimiting(RateLimits.Invitations)]
    public async Task<WorkspaceResponse> Accept(AcceptInvitationRequest request, CancellationToken ct)
    {
        var workspaceId = await members.AcceptAsync(UserId, request.Token, ct);
        return await workspaces.GetAsync(UserId, workspaceId, ct);
    }
}
