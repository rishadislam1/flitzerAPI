using System.Security.Claims;
using System.Security.Cryptography;
using Flitzer.Application;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Flitzer.Infrastructure;

public class JwtOptions
{
    public string Issuer { get; set; } = "flitzer";
    public string Audience { get; set; } = "flitzer-desktop";

    /// <summary>An ECDSA P-256 private key in PEM form. A secret: never put it in a committed file.</summary>
    public string? PrivateKeyPem { get; set; }

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>Signs access tokens with ES256, so whoever only checks them cannot make them.</summary>
public sealed class JwtKeys : IAccessTokens, IDisposable
{
    public const string SessionClaim = "sid";

    private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly JwtOptions _options;
    private readonly TimeProvider _clock;

    public JwtKeys(JwtOptions options, TimeProvider clock)
    {
        _options = options;
        _clock = clock;
        if (!string.IsNullOrWhiteSpace(options.PrivateKeyPem))
        {
            // Some hosts take only one line, with \n written out.
            _ecdsa.ImportFromPem(options.PrivateKeyPem.Replace("\\n", "\n"));
        }

        Key = new ECDsaSecurityKey(_ecdsa);
    }

    public ECDsaSecurityKey Key { get; }

    public (string Token, DateTimeOffset ExpiresAt) Issue(AppUser user, Guid sessionId)
    {
        var now = _clock.GetUtcNow();
        var expires = now + _options.AccessTokenLifetime;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(SessionClaim, sessionId.ToString()),
            ]),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.EcdsaSha256),
        });
        return (token, expires);
    }

    public void Dispose() => _ecdsa.Dispose();
}
