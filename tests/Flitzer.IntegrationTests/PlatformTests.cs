using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;

namespace Flitzer.IntegrationTests;

public class LimitedApiFactory : ApiFactory
{
    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["RateLimits:AuthPerMinute"] = "3",
    };
}

public class RateLimitTests(LimitedApiFactory api) : IClassFixture<LimitedApiFactory>
{
    [Fact]
    public async Task Slows_down_repeated_sign_in_attempts()
    {
        var client = api.Anonymous();
        var body = new { email = "nobody@example.test", password = "not the password" };
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", body)).StatusCode);
        }

        var refused = await client.PostAsJsonAsync("/api/v1/auth/login", body);
        await refused.IsProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.NotNull(refused.Headers.RetryAfter);
    }
}

public class PlatformTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Reports_health() =>
        Assert.Equal("Healthy", await api.Anonymous().GetStringAsync("/health"));

    [Fact]
    public async Task Refuses_a_body_it_cannot_read_without_saying_more()
    {
        var response = await api.Anonymous().PostAsync("/api/v1/auth/login",
            new StringContent("{", Encoding.UTF8, "application/json"));
        await response.IsProblemAsync(HttpStatusCode.BadRequest);
        Assert.DoesNotContain("Exception", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Answers_unknown_routes_with_a_problem() =>
        // An unknown route is refused like any other until the caller signs in.
        await (await api.Anonymous().GetAsync("/nothing")).IsProblemAsync(HttpStatusCode.Unauthorized);

    [Fact]
    public void Does_not_start_in_production_without_a_signing_key()
    {
        using var production = api.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        var error = Assert.ThrowsAny<Exception>(() => production.CreateClient());
        Assert.Contains("Jwt:PrivateKeyPem", error.ToString());
    }

    /// <summary>
    /// docs/openapi.v1.json is what the desktop app will be written against. After a deliberate
    /// change, run the tests with UPDATE_OPENAPI=1 and commit the file.
    /// </summary>
    [Fact]
    public async Task The_committed_API_contract_is_current()
    {
        var actual = (await api.Anonymous().GetStringAsync("/openapi/v1.json")).ReplaceLineEndings("\n").TrimEnd() + "\n";
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Flitzer.slnx")))
        {
            directory = directory.Parent!;
        }

        var file = Path.Combine(directory.FullName, "docs", "openapi.v1.json");
        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, actual);
        }

        Assert.Equal((await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n"), actual);
    }
}
