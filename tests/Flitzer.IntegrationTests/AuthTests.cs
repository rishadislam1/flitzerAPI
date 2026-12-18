using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Flitzer.Application;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.IntegrationTests;

public class AuthTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Registers_signs_in_and_reads_and_changes_the_profile()
    {
        var user = await api.UserAsync("Ada");
        var profile = await user.Client.GetAsync<ProfileResponse>("/api/v1/me");
        Assert.Equal((user.Email, "Ada"), (profile.Email, profile.DisplayName));

        var changed = await (await user.Client.PutAsJsonAsync("/api/v1/me", new { displayName = "  Ada L. " }))
            .ReadAsync<ProfileResponse>();
        Assert.Equal("Ada L.", changed.DisplayName);
    }

    [Fact]
    public async Task Stores_neither_the_password_nor_the_tokens_as_given()
    {
        var user = await api.UserAsync();
        var stored = await api.DbAsync(db => db.Users.Where(u => u.Id == user.Id).Select(u => u.PasswordHash).SingleAsync());
        Assert.DoesNotContain(TestUser.Password, stored);
        var hashes = await api.DbAsync(db => db.RefreshTokens.Select(t => t.TokenHash).ToListAsync());
        Assert.DoesNotContain(user.Tokens.RefreshToken, hashes);
        Assert.Contains(Secrets.Hash(user.Tokens.RefreshToken), hashes);
    }

    [Fact]
    public async Task Refuses_a_taken_address_in_any_case_and_bad_input()
    {
        var user = await api.UserAsync();
        var client = api.Anonymous();
        Task<HttpResponseMessage> Register(object body) => client.PostAsJsonAsync("/api/v1/auth/register", body);

        await (await Register(new { email = user.Email.ToUpperInvariant(), password = TestUser.Password, displayName = "x" }))
            .IsProblemAsync(HttpStatusCode.Conflict, "email_taken");
        await (await Register(new { email = "not-an-address", password = TestUser.Password, displayName = "x" }))
            .IsProblemAsync(HttpStatusCode.BadRequest);
        await (await Register(new { email = "a@example.test", password = "short", displayName = "x" }))
            .IsProblemAsync(HttpStatusCode.BadRequest);
        await (await Register(new { email = "a@example.test", password = "aaaaaaaaaaaaaaaa", displayName = "x" }))
            .IsProblemAsync(HttpStatusCode.BadRequest, "account_invalid");
        await (await Register(new { email = "a@example.test", password = TestUser.Password, displayName = "   " }))
            .IsProblemAsync(HttpStatusCode.BadRequest);
        // A field that does not exist is not silently dropped.
        await (await Register(new { email = "a@example.test", password = TestUser.Password, displayName = "x", admin = true }))
            .IsProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Answers_a_wrong_password_and_an_unknown_address_alike_and_locks_after_five()
    {
        var user = await api.UserAsync();
        var client = api.Anonymous();
        async Task<string> Attempt(string email, string password)
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, object>>();
            return $"{problem!["code"]} {problem["detail"]}";
        }

        var wrong = await Attempt(user.Email, "not the password");
        Assert.Equal(wrong, await Attempt("nobody@example.test", "not the password"));
        for (var i = 0; i < 4; i++)
        {
            await Attempt(user.Email, "not the password");
        }

        // Locked now: even the right password is refused, in the same words.
        Assert.Equal(wrong, await Attempt(user.Email, TestUser.Password));
    }

    [Fact]
    public async Task Exchanges_a_refresh_token_once_and_ends_the_session_when_it_comes_back()
    {
        var user = await api.UserAsync();
        var client = api.Anonymous();
        var first = user.Tokens.RefreshToken;
        var next = await client.PostAsync<TokenResponse>("/api/v1/auth/refresh", new { refreshToken = first });
        Assert.NotEqual(first, next.RefreshToken);
        user.Use(next);
        await user.Client.GetAsync<ProfileResponse>("/api/v1/me");

        await (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first }))
            .IsProblemAsync(HttpStatusCode.Unauthorized, "invalid_refresh_token");
        // The newer token and the access token of that session stop working too.
        await (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = next.RefreshToken }))
            .IsProblemAsync(HttpStatusCode.Unauthorized);
        await (await user.Client.GetAsync("/api/v1/me")).IsProblemAsync(HttpStatusCode.Unauthorized);
        var events = await api.DbAsync(db => db.AuditEvents.Where(e => e.UserId == user.Id).Select(e => e.Action).ToListAsync());
        Assert.Contains("session.token_reused", events);
    }

    [Fact]
    public async Task Only_one_of_two_simultaneous_exchanges_succeeds()
    {
        var user = await api.UserAsync();
        var body = new { refreshToken = user.Tokens.RefreshToken };
        var answers = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => api.Anonymous().PostAsJsonAsync("/api/v1/auth/refresh", body)));
        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        Assert.All(answers.Where(a => a.StatusCode != HttpStatusCode.OK),
            a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode));
    }

    [Fact]
    public async Task A_refresh_token_runs_out()
    {
        var user = await api.UserAsync();
        api.Clock.Ahead = TimeSpan.FromDays(31);
        try
        {
            await (await api.Anonymous().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = user.Tokens.RefreshToken }))
                .IsProblemAsync(HttpStatusCode.Unauthorized);
        }
        finally
        {
            api.Clock.Ahead = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task Signs_out_one_session_or_all_of_them_at_once()
    {
        var user = await api.UserAsync();
        var laptop = user.Tokens;
        await user.SignInAsync();
        var sessions = await user.Client.GetAsync<List<SessionResponse>>("/api/v1/me/sessions");
        Assert.Equal(2, sessions.Count);
        Assert.Single(sessions, s => s.Current);

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync("/api/v1/auth/logout", null)).StatusCode);
        await (await user.Client.GetAsync("/api/v1/me")).IsProblemAsync(HttpStatusCode.Unauthorized);
        user.Use(laptop);
        await user.Client.GetAsync<ProfileResponse>("/api/v1/me");

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.PostAsync("/api/v1/auth/logout-all", null)).StatusCode);
        await (await user.Client.GetAsync("/api/v1/me")).IsProblemAsync(HttpStatusCode.Unauthorized);
        await (await api.Anonymous().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = laptop.RefreshToken }))
            .IsProblemAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Changing_the_password_needs_the_old_one_and_signs_other_devices_out()
    {
        var user = await api.UserAsync();
        var other = user.Tokens;
        await user.SignInAsync();
        const string replacement = "another long passphrase";

        await (await user.Client.PutAsJsonAsync("/api/v1/me/password",
            new { currentPassword = "wrong one here", newPassword = replacement }))
            .IsProblemAsync(HttpStatusCode.BadRequest, "account_invalid");
        var done = await user.Client.PutAsJsonAsync("/api/v1/me/password",
            new { currentPassword = TestUser.Password, newPassword = replacement });
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);

        await user.Client.GetAsync<ProfileResponse>("/api/v1/me");
        user.Use(other);
        await (await user.Client.GetAsync("/api/v1/me")).IsProblemAsync(HttpStatusCode.Unauthorized);
        await user.SignInAsync(replacement);

        var account = await user.Client.GetAsync<List<AuditEventResponse>>("/api/v1/me/audit");
        Assert.Contains(account, e => e.Action == "user.password_changed");
        Assert.Equal("login.succeeded", account[0].Action);
        var older = await user.Client.GetAsync<List<AuditEventResponse>>($"/api/v1/me/audit?before={account[0].Id}");
        Assert.Equal(account.Count - 1, older.Count);
    }

    [Theory]
    [InlineData("/api/v1/me")]
    [InlineData("/api/v1/workspaces")]
    [InlineData("/api/v1/organizations")]
    public async Task Everything_else_needs_a_valid_token(string url)
    {
        var client = api.Anonymous();
        await (await client.GetAsync(url)).IsProblemAsync(HttpStatusCode.Unauthorized);
        // Signed by someone else: a well-formed token with a different signature.
        var user = await api.UserAsync();
        var forged = user.Tokens.AccessToken[..^8] + "AAAAAAAA";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        await (await client.GetAsync(url)).IsProblemAsync(HttpStatusCode.Unauthorized);
    }
}
