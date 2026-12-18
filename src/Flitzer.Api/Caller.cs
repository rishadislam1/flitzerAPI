using System.Security.Claims;
using Flitzer.Domain;
using Flitzer.Infrastructure;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Flitzer.Api;

/// <summary>Who is calling, taken from the validated access token.</summary>
public static class Caller
{
    public static Guid UserId(this ClaimsPrincipal user) => Read(user, JwtRegisteredClaimNames.Sub);

    public static Guid SessionId(this ClaimsPrincipal user) => Read(user, JwtKeys.SessionClaim);

    private static Guid Read(ClaimsPrincipal user, string claim) =>
        Guid.TryParse(user.FindFirstValue(claim), out var id)
            ? id
            : throw new UnauthorizedException("invalid_token", "Sign in again.");
}
