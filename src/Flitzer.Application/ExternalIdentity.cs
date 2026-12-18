using System.ComponentModel.DataAnnotations;

namespace Flitzer.Application;

/// <summary>What the desktop app received from Google, to be exchanged here where the secret is.</summary>
public record GoogleSignInRequest(
    [Required, StringLength(2000)] string Code,
    [Required, StringLength(128, MinimumLength = 43)] string CodeVerifier,
    [Required, StringLength(200)] string RedirectUri,
    [Required, StringLength(128, MinimumLength = 16)] string Nonce,
    [StringLength(Limits.Name)] string? DeviceName = null);

public record GoogleProvider(string ClientId);

/// <summary>The sign-in methods this server offers besides a password.</summary>
public record ProvidersResponse(GoogleProvider? Google);

/// <summary>A person as the provider vouches for them, with a verified address.</summary>
public record ExternalUser(string Subject, string Email, string Name);

public interface IGoogleIdentity
{
    /// <summary>Null when Google sign-in is not configured.</summary>
    string? ClientId { get; }

    Task<ExternalUser> ExchangeAsync(GoogleSignInRequest request, CancellationToken cancellationToken);
}
