using Flitzer.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Flitzer.Api.Controllers;

[Route("api/v1/auth")]
public class AuthController(AuthService auth) : ApiController
{
    [HttpPost("register"), AllowAnonymous, EnableRateLimiting(RateLimits.Auth)]
    [ProducesResponseType<ProfileResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct) =>
        Created("/api/v1/me", await auth.RegisterAsync(request, ct));

    [HttpPost("login"), AllowAnonymous, EnableRateLimiting(RateLimits.Auth)]
    public Task<TokenResponse> Login(LoginRequest request, CancellationToken ct) => auth.LoginAsync(request, ct);

    [HttpPost("refresh"), AllowAnonymous, EnableRateLimiting(RateLimits.Auth)]
    public Task<TokenResponse> Refresh(RefreshRequest request, CancellationToken ct) => auth.RefreshAsync(request, ct);

    /// <summary>Ends the session the access token belongs to.</summary>
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await auth.LogoutAsync(UserId, User.SessionId(), ct);
        return NoContent();
    }

    [HttpPost("logout-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        await auth.LogoutEverywhereAsync(UserId, ct);
        return NoContent();
    }
}
