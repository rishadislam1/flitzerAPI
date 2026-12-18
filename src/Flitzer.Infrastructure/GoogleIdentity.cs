using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Flitzer.Infrastructure;

public class GoogleOptions
{
    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }
}

/// <summary>Exchanges an authorization code with Google and checks the identity token it returns.</summary>
public class GoogleIdentity(GoogleOptions options, HttpClient http) : IGoogleIdentity
{
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string KeysEndpoint = "https://www.googleapis.com/oauth2/v3/certs";

    public string? ClientId =>
        string.IsNullOrWhiteSpace(options.ClientId) || string.IsNullOrWhiteSpace(options.ClientSecret)
            ? null
            : options.ClientId;

    public async Task<ExternalUser> ExchangeAsync(GoogleSignInRequest request, CancellationToken cancellationToken)
    {
        var clientId = ClientId ?? throw new NotFoundException("Google sign-in is not set up on this server.");

        // Only the loopback address an installed app listens on.
        if (!Uri.TryCreate(request.RedirectUri, UriKind.Absolute, out var redirect)
            || redirect.Scheme != Uri.UriSchemeHttp || redirect.Host != "127.0.0.1"
            || redirect.AbsolutePath != "/callback")
        {
            throw new InvalidInputException("invalid_redirect", "The sign-in could not be completed.");
        }

        using var response = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = request.Code,
            ["code_verifier"] = request.CodeVerifier,
            ["redirect_uri"] = request.RedirectUri,
            ["client_id"] = clientId,
            ["client_secret"] = options.ClientSecret!,
        }), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw Refused();
        }

        var tokens = await response.Content.ReadFromJsonAsync<Tokens>(cancellationToken);
        var keys = new JsonWebKeySet(await http.GetStringAsync(KeysEndpoint, cancellationToken));
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(tokens?.IdToken ?? "", new TokenValidationParameters
        {
            ValidIssuers = ["https://accounts.google.com", "accounts.google.com"],
            ValidAudience = clientId,
            IssuerSigningKeys = keys.GetSigningKeys(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
        });

        if (!result.IsValid
            || Claim(result, "nonce") != request.Nonce
            || Claim(result, "email_verified")?.ToLowerInvariant() != "true"
            || Claim(result, "sub") is not { Length: > 0 } subject
            || Claim(result, "email") is not { Length: > 0 and <= Limits.Email } email)
        {
            throw Refused();
        }

        var name = Claim(result, "name") is { Length: > 0 } given ? given : email.Split('@')[0];
        return new ExternalUser(subject, email, name[..Math.Min(name.Length, Limits.Name)]);
    }

    private static string? Claim(TokenValidationResult result, string name) =>
        result.Claims.TryGetValue(name, out var value) ? value?.ToString() : null;

    private static UnauthorizedException Refused() => new("google_sign_in_failed", "Google sign-in failed. Try again.");

    private sealed record Tokens([property: JsonPropertyName("id_token")] string? IdToken);
}
