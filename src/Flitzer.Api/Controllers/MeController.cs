using Flitzer.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Flitzer.Api.Controllers;

[Route("api/v1/me")]
public class MeController(AuthService auth, Audit audit) : ApiController
{
    [HttpGet]
    public Task<ProfileResponse> Get() => auth.ProfileAsync(UserId);

    [HttpPut]
    public Task<ProfileResponse> Update(UpdateProfileRequest request, CancellationToken ct) =>
        auth.UpdateProfileAsync(UserId, request, ct);

    /// <summary>Also signs out every other device.</summary>
    [HttpPut("password"), EnableRateLimiting(RateLimits.Auth)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(UserId, User.SessionId(), request, ct);
        return NoContent();
    }

    [HttpGet("sessions")]
    public Task<List<SessionResponse>> Sessions(CancellationToken ct) =>
        auth.SessionsAsync(UserId, User.SessionId(), ct);

    [HttpDelete("sessions/{sessionId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> EndSession(Guid sessionId, CancellationToken ct)
    {
        await auth.LogoutAsync(UserId, sessionId, ct);
        return NoContent();
    }

    /// <summary>Events about the account itself, newest first.</summary>
    [HttpGet("audit")]
    public Task<List<AuditEventResponse>> AccountAudit(Guid? before, CancellationToken ct) =>
        audit.ForAccountAsync(UserId, before, ct);
}
