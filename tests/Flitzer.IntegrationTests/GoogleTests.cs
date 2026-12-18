using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Flitzer.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Flitzer.IntegrationTests;

/// <summary>Stands in for Google: exchanges any code for a token signed with its own key.</summary>
public class FakeGoogle : HttpMessageHandler
{
    public const string ClientId = "test-client";
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "k1" };

    public string Email { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Audience { get; set; } = ClientId;
    public bool Verified { get; set; } = true;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        object body;
        if (request.RequestUri!.Host == "oauth2.googleapis.com")
        {
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "https://accounts.google.com",
                Audience = Audience,
                Expires = DateTime.UtcNow.AddMinutes(5),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = Subject,
                    ["email"] = Email,
                    ["email_verified"] = Verified,
                    ["name"] = "Gina",
                    ["nonce"] = Nonce,
                },
                SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
            });
            body = new { id_token = token };
        }
        else
        {
            var parameters = _key.Rsa.ExportParameters(false);
            body = new
            {
                keys = new[]
                {
                    new
                    {
                        kty = "RSA", use = "sig", kid = "k1", alg = "RS256",
                        n = Base64UrlEncoder.Encode(parameters.Modulus!), e = Base64UrlEncoder.Encode(parameters.Exponent!),
                    },
                },
            };
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        });
    }
}

public class GoogleFactory : ApiFactory
{
    public FakeGoogle Google { get; } = new();

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["Google:ClientId"] = FakeGoogle.ClientId,
        ["Google:ClientSecret"] = "test-secret",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
            services.AddKeyedSingleton("google", (_, _) => new HttpClient(Google)));
    }
}

public class GoogleTests(GoogleFactory factory) : IClassFixture<GoogleFactory>
{
    private const string Nonce = "nonce-nonce-nonce-nonce";

    private static object Grant(string nonce = Nonce, string redirect = "http://127.0.0.1:5000/callback") => new
    {
        code = "code",
        codeVerifier = new string('v', 43),
        redirectUri = redirect,
        nonce,
        deviceName = "Test",
    };

    private void Person(string email, string subject)
    {
        factory.Google.Email = email;
        factory.Google.Subject = subject;
        factory.Google.Nonce = Nonce;
        factory.Google.Audience = FakeGoogle.ClientId;
        factory.Google.Verified = true;
    }

    [Fact]
    public async Task OffersItsClientIdAndSignsTheSamePersonIntoOneAccount()
    {
        var client = factory.Anonymous();
        var providers = await client.GetAsync<ProvidersResponse>("/api/v1/auth/providers");
        Assert.Equal(FakeGoogle.ClientId, providers.Google!.ClientId);

        Person($"gina-{Guid.NewGuid():N}@example.test", Guid.NewGuid().ToString());
        var first = await client.PostAsync<TokenResponse>("/api/v1/auth/google", Grant());
        client.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken);
        var me = await client.GetAsync<ProfileResponse>("/api/v1/me");
        Assert.Equal("Gina", me.DisplayName);

        var again = await factory.Anonymous().PostAsync<TokenResponse>("/api/v1/auth/google", Grant());
        client.DefaultRequestHeaders.Authorization = new("Bearer", again.AccessToken);
        Assert.Equal(me.Id, (await client.GetAsync<ProfileResponse>("/api/v1/me")).Id);
    }

    [Fact]
    public async Task DoesNotTakeOverAPasswordAccountUntilItsOwnerConnectsGoogle()
    {
        var user = await factory.UserAsync("pat");
        Person(user.Email, Guid.NewGuid().ToString());
        await (await factory.Anonymous().PostAsJsonAsync("/api/v1/auth/google", Grant()))
            .IsProblemAsync(HttpStatusCode.Conflict, "password_required");

        var linked = await user.Client.PostAsJsonAsync("/api/v1/auth/google/link", Grant());
        Assert.Equal(HttpStatusCode.NoContent, linked.StatusCode);
        await factory.Anonymous().PostAsync<TokenResponse>("/api/v1/auth/google", Grant());

        var other = await factory.UserAsync("sam");
        await (await other.Client.PostAsJsonAsync("/api/v1/auth/google/link", Grant()))
            .IsProblemAsync(HttpStatusCode.Conflict, "google_in_use");
    }

    [Fact]
    public async Task RefusesATokenThatIsNotForThisSignIn()
    {
        var client = factory.Anonymous();

        async Task Refused(Action change, object? grant = null)
        {
            Person($"x-{Guid.NewGuid():N}@example.test", Guid.NewGuid().ToString());
            change();
            var response = await client.PostAsJsonAsync("/api/v1/auth/google", grant ?? Grant());
            await response.IsProblemAsync(HttpStatusCode.Unauthorized, "google_sign_in_failed");
        }

        await Refused(() => factory.Google.Audience = "another-app");
        await Refused(() => factory.Google.Verified = false);
        await Refused(() => factory.Google.Nonce = "a-different-nonce-value");

        await (await client.PostAsJsonAsync("/api/v1/auth/google", Grant(redirect: "https://evil.test/callback")))
            .IsProblemAsync(HttpStatusCode.BadRequest, "invalid_redirect");
    }
}
