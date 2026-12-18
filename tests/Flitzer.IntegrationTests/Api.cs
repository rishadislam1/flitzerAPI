using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Flitzer.Application;
using Flitzer.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Flitzer.IntegrationTests;

/// <summary>The system clock, which a test can move forward.</summary>
public class TestClock : TimeProvider
{
    public TimeSpan Ahead { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
}

/// <summary>
/// The real API on a database of its own, which is created for the test class and dropped after it.
/// FLITZER_TEST_DB names a PostgreSQL server where databases may be created.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _database = $"flitzer_test_{Guid.NewGuid():N}";

    public TestClock Clock { get; } = new();

    protected virtual IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>();

    private static string PostgresServer =>
        Environment.GetEnvironmentVariable("FLITZER_TEST_DB")
        ?? throw new InvalidOperationException(
            "Set FLITZER_TEST_DB to a PostgreSQL connection string for tests, for example " +
            "\"Host=127.0.0.1;Username=postgres;Password=...\".");

    private string ConnectionString =>
        new NpgsqlConnectionStringBuilder(PostgresServer) { Database = _database, Pooling = true }.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Flitzer", ConnectionString);
        // High, so only the tests about limits meet them.
        var settings = new Dictionary<string, string>
        {
            ["RateLimits:AuthPerMinute"] = "10000",
            ["RateLimits:InvitationsPerHour"] = "10000",
            ["RateLimits:RequestsPerMinute"] = "100000",
            ["Logging:LogLevel:Default"] = "Warning",
        };
        foreach (var (key, value) in Settings)
        {
            settings[key] = value;
        }

        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
    }

    public async Task InitializeAsync()
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        using (var scope = Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }

        await DisposeAsync();
    }

    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public HttpClient Anonymous() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
    });

    /// <summary>A new account, signed in.</summary>
    public async Task<TestUser> UserAsync(string? name = null)
    {
        var client = Anonymous();
        var email = $"{name ?? "user"}-{Guid.NewGuid():N}@example.test";
        var profile = await client.PostAsync<ProfileResponse>("/api/v1/auth/register",
            new { email, password = TestUser.Password, displayName = name ?? "User" }, HttpStatusCode.Created);
        var user = new TestUser(this, profile.Id, email, client);
        await user.SignInAsync();
        return user;
    }
}

public class TestUser(ApiFactory factory, Guid id, string email, HttpClient client)
{
    public const string Password = "correct horse battery staple";

    public Guid Id => id;
    public string Email => email;
    public HttpClient Client => client;
    public ApiFactory Factory => factory;
    public TokenResponse Tokens { get; private set; } = null!;

    public async Task SignInAsync(string password = Password)
    {
        Tokens = await client.PostAsync<TokenResponse>("/api/v1/auth/login",
            new { email, password, deviceName = "Test" });
        Use(Tokens);
    }

    public void Use(TokenResponse tokens) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

    public Task<WorkspaceResponse> WorkspaceAsync(string name = "Team") =>
        client.PostAsync<WorkspaceResponse>("/api/v1/workspaces", new { name }, HttpStatusCode.Created);

    public Task<CreatedInvitationResponse> InviteAsync(Guid workspace, string address, string role = "editor") =>
        client.PostAsync<CreatedInvitationResponse>($"/api/v1/workspaces/{workspace}/invitations",
            new { email = address, role }, HttpStatusCode.Created);

    /// <summary>Invites the other person, who accepts.</summary>
    public async Task<TestUser> AddMemberAsync(Guid workspace, string role = "editor")
    {
        var other = await factory.UserAsync(role);
        var invitation = await InviteAsync(workspace, other.Email, role);
        await other.Client.PostAsync<WorkspaceResponse>("/api/v1/invitations/accept", new { token = invitation.Token });
        return other;
    }
}

public static class Http
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    public static async Task<T> GetAsync<T>(this HttpClient client, string url) =>
        await (await client.GetAsync(url)).ReadAsync<T>();

    public static async Task<T> PostAsync<T>(this HttpClient client, string url, object body,
        HttpStatusCode expected = HttpStatusCode.OK) =>
        await (await client.PostAsJsonAsync(url, body)).ReadAsync<T>(expected);

    /// <summary>Checks the status, and the machine-readable code of the problem when one is given.</summary>
    public static async Task IsProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        if (code is not null)
        {
            Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        }
    }
}
