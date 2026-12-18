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
            Load(options.PrivateKeyPem);
        }

        Key = new ECDsaSecurityKey(_ecdsa);
    }

    public ECDsaSecurityKey Key { get; }

    /// <summary>
    /// Takes a PEM file's text, or the key alone as one line of base64 (PKCS #8), which survives
    /// being pasted into a hosting service's form. The error never repeats any of the value.
    /// </summary>
    private void Load(string value)
    {
        // Some hosts take only one line, with \n written out; quotes often come along by mistake.
        var text = value.Trim().Trim('"', '\'').Replace("\\n", "\n").Trim();
        var pem = text.Contains("-----BEGIN", StringComparison.Ordinal);
        try
        {
            if (pem)
            {
                _ecdsa.ImportFromPem(text);
            }
            else
            {
                _ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(text), out _);
            }

            // A public key imports too, and would only fail at the first sign-in.
            _ecdsa.ExportParameters(true);
            if (_ecdsa.KeySize != 256)
            {
                throw new CryptographicException("Not a P-256 key.");
            }
        }
        catch (Exception error) when (error is ArgumentException or FormatException or CryptographicException)
        {
            throw new InvalidOperationException(
                $"Jwt:PrivateKeyPem is not a usable ECDSA P-256 private key. The value has {text.Length} characters "
                + $"and {(pem ? "a" : "no")} BEGIN line. See docs/DEPLOYMENT.md.");
        }
    }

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
