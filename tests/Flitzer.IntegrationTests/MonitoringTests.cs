using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Flitzer.IntegrationTests;

public class Mailbox : IEmailSender
{
    public ConcurrentQueue<(string To, string Subject, string Body)> Sent { get; } = new();
    public int FailuresLeft { get; set; }
    public bool Available => true;

    public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        if (FailuresLeft > 0)
        {
            FailuresLeft--;
            throw new InvalidOperationException("The mail server is away.");
        }

        Sent.Enqueue((to, subject, body));
        return Task.CompletedTask;
    }
}

/// <summary>The API with a runner key, a secret key, a mailbox, and the scheduler driven by the test.</summary>
public class MonitoringFactory : ApiFactory
{
    public const string Key = "a-runner-key-for-tests-0123456789abcdef";

    public Mailbox Mail { get; } = new();

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["Monitoring:SchedulerEnabled"] = "false",
        ["Monitoring:RunnerKey"] = Key,
        ["Monitoring:SecretKeys:v1"] = Convert.ToBase64String(new byte[32]),
        ["Monitoring:SecretKeyVersion"] = "v1",
        ["Monitoring:MaxMonitorsPerWorkspace"] = "3",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(Mail));
    }

    public async Task SchedulerAsync(Func<RunQueue, Task> step)
    {
        using var scope = Services.CreateScope();
        await step(scope.ServiceProvider.GetRequiredService<RunQueue>());
    }
}

public class MonitoringTests(MonitoringFactory api) : IClassFixture<MonitoringFactory>
{
    private static string Url(Guid workspace, string rest = "") => $"/api/v1/workspaces/{workspace}/monitors{rest}";

    private static object Check(string name = "Health", string url = "https://api.example.com/health",
        int interval = 5, int threshold = 1, Guid[]? alert = null, object? secrets = null,
        string[]? hosts = null, object[]? headers = null) => new
        {
            name,
            kind = "request",
            intervalMinutes = interval,
            method = "GET",
            url,
            headers = headers ?? [],
            failureThreshold = threshold,
            alertUserIds = alert ?? [],
            secrets,
            allowedHosts = hosts ?? [],
        };

    private HttpClient Runner(string key = MonitoringFactory.Key)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Runner-Key", key);
        return client;
    }

    private async Task<RunnerJob?> ClaimAsync()
    {
        var response = await Runner().PostAsJsonAsync("/internal/runner/claim", new { });
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : await response.Content.ReadFromJsonAsync<RunnerJob>(Http.Json);
    }

    private Task<HttpResponseMessage> ReportAsync(Guid run, string outcome, string? error = null, int ms = 40) =>
        Runner().PostAsJsonAsync($"/internal/runner/runs/{run}/result", new
        {
            outcome,
            durationMs = ms + 1,
            responseMs = ms,
            httpStatus = outcome == "passed" ? 200 : 500,
            total = 1,
            failed = outcome == "passed" ? 0 : 1,
            error,
            report = new { requests = new[] { new { name = "Check", passed = outcome == "passed" } } },
        });

    private async Task<(TestUser Owner, Guid Workspace)> TeamAsync()
    {
        // One queue and one clock serve the class: start each test with neither left over.
        api.Clock.Ahead = TimeSpan.Zero;
        await api.DbAsync(db => db.Monitors.ExecuteDeleteAsync());
        var owner = await api.UserAsync("Owner");
        return (owner, (await owner.WorkspaceAsync()).Id);
    }

    private static Task<MonitorResponse> Create(TestUser user, Guid workspace, object monitor) =>
        user.Client.PostAsync<MonitorResponse>(Url(workspace), monitor, HttpStatusCode.Created);

    private async Task RunOnceAsync(TestUser user, Guid workspace, Guid monitor, string outcome, int ms = 40)
    {
        await user.Client.PostAsync<RunSummary>(Url(workspace, $"/{monitor}/runs"), new { });
        var job = await ClaimAsync();
        var sent = await ReportAsync(job!.RunId, outcome, outcome == "passed" ? null : "Status 500", ms);
        Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);
    }

    private Task<MonitorResponse> Get(TestUser user, Guid workspace, Guid monitor) =>
        user.Client.GetAsync<MonitorResponse>(Url(workspace, $"/{monitor}"));

    [Fact]
    public async Task Members_see_monitors_editors_manage_them_and_outsiders_find_nothing()
    {
        var (owner, workspace) = await TeamAsync();
        var editor = await owner.AddMemberAsync(workspace);
        var viewer = await owner.AddMemberAsync(workspace, "viewer");
        var outsider = await api.UserAsync("Outsider");
        var monitor = await Create(editor, workspace, Check());

        Assert.Equal("Health", (await Get(viewer, workspace, monitor.Id)).Name);
        foreach (var path in new[] { $"/{monitor.Id}/pause", $"/{monitor.Id}/resume", $"/{monitor.Id}/runs" })
        {
            var refused = await viewer.Client.PostAsJsonAsync(Url(workspace, path), new { });
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.Client.PostAsJsonAsync(Url(workspace), Check())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.Client.DeleteAsync(Url(workspace, $"/{monitor.Id}"))).StatusCode);
        foreach (var path in new[] { "", $"/{monitor.Id}", $"/{monitor.Id}/runs", $"/{monitor.Id}/stats" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync(Url(workspace, path))).StatusCode);
        }

        // Another workspace's address does not reach this monitor either.
        var other = (await outsider.WorkspaceAsync()).Id;
        Assert.Equal(HttpStatusCode.NotFound,
            (await outsider.Client.GetAsync(Url(other, $"/{monitor.Id}"))).StatusCode);
    }

    [Fact]
    public async Task The_runner_needs_its_key_and_a_result_counts_once()
    {
        var (owner, workspace) = await TeamAsync();
        var wrong = await Runner("not-the-key").PostAsJsonAsync("/internal/runner/claim", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        // A signed-in user is not a worker.
        var user = await owner.Client.PostAsJsonAsync("/internal/runner/claim", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, user.StatusCode);

        var monitor = await Create(owner, workspace, Check());
        await owner.Client.PostAsync<RunSummary>(Url(workspace, $"/{monitor.Id}/runs"), new { });
        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ClaimAsync()));
        var job = Assert.Single(claims, c => c is not null)!;
        Assert.Equal("https://api.example.com/health", job.Request!.Url);
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(job.RunId, "passed")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ReportAsync(job.RunId, "failed")).StatusCode);
        Assert.Equal(MonitorState.Up, (await Get(owner, workspace, monitor.Id)).State);
    }

    [Fact]
    public async Task Failures_alert_once_and_recovery_alerts_again()
    {
        var (owner, workspace) = await TeamAsync();
        var me = (await owner.Client.GetAsync<MemberResponse[]>($"/api/v1/workspaces/{workspace}/members"))[0].UserId;
        var monitor = await Create(owner, workspace, Check(threshold: 2, alert: [me]));
        api.Mail.Sent.Clear();

        await RunOnceAsync(owner, workspace, monitor.Id, "passed", 20);
        await RunOnceAsync(owner, workspace, monitor.Id, "failed", 100);
        Assert.Equal(MonitorState.Up, (await Get(owner, workspace, monitor.Id)).State);
        await RunOnceAsync(owner, workspace, monitor.Id, "failed", 60);
        await RunOnceAsync(owner, workspace, monitor.Id, "failed", 60);
        Assert.Equal(MonitorState.Down, (await Get(owner, workspace, monitor.Id)).State);
        await api.SchedulerAsync(q => q.DeliverAsync(default));
        var alert = Assert.Single(api.Mail.Sent);
        Assert.Equal("Down: Health", alert.Subject);
        Assert.Contains("Status 500", alert.Body);

        await RunOnceAsync(owner, workspace, monitor.Id, "passed", 20);
        await api.SchedulerAsync(q => q.DeliverAsync(default));
        Assert.Equal(["Down: Health", "Recovered: Health"], api.Mail.Sent.Select(m => m.Subject));

        var stats = await owner.Client.GetAsync<MonitorStats>(Url(workspace, $"/{monitor.Id}/stats?days=1"));
        Assert.Equal((5, 2, 40.0), (stats.Runs, stats.Passed, stats.Uptime!.Value));
        Assert.Equal((52, 100), (stats.AverageResponseMs!.Value, stats.P95ResponseMs!.Value));
        var runs = await owner.Client.GetAsync<List<RunSummary>>(Url(workspace, $"/{monitor.Id}/runs"));
        Assert.Equal(5, runs.Count);
        var detail = await owner.Client.GetAsync<RunDetail>(Url(workspace, $"/{monitor.Id}/runs/{runs[0].Id}"));
        Assert.Equal("Check", detail.Report!.Value.GetProperty("requests")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task An_email_that_fails_is_tried_again()
    {
        var (owner, workspace) = await TeamAsync();
        var me = (await owner.Client.GetAsync<MemberResponse[]>($"/api/v1/workspaces/{workspace}/members"))[0].UserId;
        var monitor = await Create(owner, workspace, Check(alert: [me]));
        api.Mail.Sent.Clear();
        api.Mail.FailuresLeft = 1;
        await RunOnceAsync(owner, workspace, monitor.Id, "failed");

        await api.SchedulerAsync(q => q.DeliverAsync(default));
        var waiting = Assert.Single(
            await owner.Client.GetAsync<List<AlertResponse>>(Url(workspace, $"/{monitor.Id}/alerts")));
        Assert.Equal((null, 1, "Sending failed."), (waiting.SentAt, waiting.Attempts, waiting.Error));
        api.Clock.Ahead += TimeSpan.FromMinutes(3);
        await api.SchedulerAsync(q => q.DeliverAsync(default));
        Assert.Single(api.Mail.Sent);
    }

    [Fact]
    public async Task The_schedule_queues_due_monitors_once_and_pausing_stops_it()
    {
        var (owner, workspace) = await TeamAsync();
        var monitor = await Create(owner, workspace, Check());

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => api.SchedulerAsync(q => q.QueueDueAsync(default))));
        var job = await ClaimAsync();
        Assert.NotNull(job);
        Assert.Null(await ClaimAsync());
        await ReportAsync(job.RunId, "passed");

        await api.SchedulerAsync(q => q.QueueDueAsync(default));
        Assert.Null(await ClaimAsync());
        api.Clock.Ahead += TimeSpan.FromMinutes(6);
        await api.SchedulerAsync(q => q.QueueDueAsync(default));
        job = await ClaimAsync();
        Assert.NotNull(job);
        await ReportAsync(job.RunId, "passed");

        await owner.Client.PostAsync<MonitorResponse>(Url(workspace, $"/{monitor.Id}/pause"), new { });
        api.Clock.Ahead += TimeSpan.FromMinutes(6);
        await api.SchedulerAsync(q => q.QueueDueAsync(default));
        Assert.Null(await ClaimAsync());
        await owner.Client.PostAsync<MonitorResponse>(Url(workspace, $"/{monitor.Id}/resume"), new { });
        await api.SchedulerAsync(q => q.QueueDueAsync(default));
        Assert.NotNull(await ClaimAsync());
    }

    [Fact]
    public async Task A_silent_worker_ends_the_run_without_calling_the_api_down()
    {
        var (owner, workspace) = await TeamAsync();
        var monitor = await Create(owner, workspace, Check());
        await owner.Client.PostAsync<RunSummary>(Url(workspace, $"/{monitor.Id}/runs"), new { });
        var job = await ClaimAsync();

        api.Clock.Ahead += TimeSpan.FromMinutes(10);
        await api.SchedulerAsync(q => q.SweepAsync(default));
        var after = await Get(owner, workspace, monitor.Id);
        Assert.Equal((RunStatus.Error, MonitorState.Unknown), (after.LastRun!.Status, after.State));
        Assert.Equal(HttpStatusCode.Conflict, (await ReportAsync(job!.RunId, "passed")).StatusCode);
    }

    [Fact]
    public async Task Secrets_are_stored_encrypted_bound_to_hosts_and_never_returned()
    {
        var (owner, workspace) = await TeamAsync();
        object Secret(string[] hosts, object? secrets) => Check(secrets: secrets, hosts: hosts,
            headers: [new { name = "Authorization", value = "Bearer {{token}}" }]);

        async Task Refused(object body, string code) =>
            await (await owner.Client.PostAsJsonAsync(Url(workspace), body))
                .IsProblemAsync(HttpStatusCode.BadRequest, code);

        await Refused(Secret([], new { token = "s3cret-value" }), "hosts_required");
        await Refused(
            Check(headers: [new { name = "Authorization", value = "Bearer abc123" }]), "secret_in_header");

        var monitor = await Create(owner, workspace, Secret(["api.example.com"], new { token = "s3cret-value" }));
        Assert.Equal(["token"], monitor.SecretNames);
        var shown = await (await owner.Client.GetAsync(Url(workspace))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("s3cret-value", shown);
        var stored = await api.DbAsync(db => db.Monitors.FindAsync(monitor.Id).AsTask());
        Assert.StartsWith("v1:", stored!.SecretsCipher);
        Assert.DoesNotContain("s3cret-value", stored.SecretsCipher);

        // Keeping the secret while pointing it somewhere new is refused.
        var moved = await owner.Client.PutAsJsonAsync(
            Url(workspace, $"/{monitor.Id}"), Secret(["evil.example.net"], null));
        await moved.IsProblemAsync(HttpStatusCode.BadRequest, "secrets_required");

        await owner.Client.PostAsync<RunSummary>(Url(workspace, $"/{monitor.Id}/runs"), new { });
        var job = await ClaimAsync();
        Assert.Equal("s3cret-value", job!.Secrets["token"]);
        Assert.Equal(["api.example.com"], job.AllowedHosts);
    }

    [Fact]
    public async Task A_collection_monitor_takes_the_shared_items_to_the_worker()
    {
        var (owner, workspace) = await TeamAsync();
        Guid collection = Guid.NewGuid(), folder = Guid.NewGuid(), request = Guid.NewGuid();
        object Item(Guid id, string kind, Guid? parent, string content) =>
            new { id, kind, baseVersion = 0, parentId = parent, name = kind, position = 0, content, deleted = false };
        await owner.Client.PostAsync<PushResponse>($"/api/v1/workspaces/{workspace}/sync", new
        {
            changes = new[]
            {
                Item(collection, "collection", null, "{\"variables\":[]}"),
                Item(folder, "folder", collection, "{}"),
                Item(request, "request", folder, "{\"definition\":{}}"),
            },
        });
        var body = new
        {
            name = "Folder tests",
            kind = "collection",
            intervalMinutes = 60,
            collectionId = folder,
            failureThreshold = 1,
        };
        var monitor = await Create(owner, workspace, body);
        await owner.Client.PostAsync<RunSummary>(Url(workspace, $"/{monitor.Id}/runs"), new { });
        var job = await ClaimAsync();

        Assert.Equal([folder, request], job!.Items.Select(i => i.Id));
        Assert.Equal((folder, "{\"variables\":[]}"), (job.RootId!.Value, job.Items[0].Content));
        await ReportAsync(job.RunId, "passed");

        // Deleted from the workspace: the next run says so instead of running nothing.
        await owner.Client.PostAsync<PushResponse>($"/api/v1/workspaces/{workspace}/sync", new
        {
            changes = new[]
            {
                new { id = collection, kind = "collection", baseVersion = 1, name = "c", position = 0,
                    content = "{}", deleted = true },
            },
        });
        await owner.Client.PostAsync<RunSummary>(Url(workspace, $"/{monitor.Id}/runs"), new { });
        Assert.Null(await ClaimAsync());
        Assert.Equal("The collection no longer exists.",
            (await Get(owner, workspace, monitor.Id)).LastRun!.Error);
    }

    [Fact]
    public async Task Limits_are_published_and_enforced_and_alerts_go_only_to_members()
    {
        var (owner, workspace) = await TeamAsync();
        var limits = await owner.Client.GetAsync<MonitorLimits>("/api/v1/monitoring/limits");
        Assert.Equal((5, 3, true, true), (limits.MinIntervalMinutes, limits.MaxMonitorsPerWorkspace,
            limits.SecretsAvailable, limits.EmailAvailable));

        async Task Refused(object body, string code) =>
            await (await owner.Client.PostAsJsonAsync(Url(workspace), body))
                .IsProblemAsync(HttpStatusCode.BadRequest, code);

        await Refused(Check(interval: 1), "interval_too_short");
        await Refused(Check(alert: [Guid.NewGuid()]), "not_a_member");
        await Refused(Check(url: "file:///etc/passwd"), "invalid_url");
        await Refused(Check(url: "https://user:pw@example.com/"), "invalid_url");

        var answers = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(i => owner.Client.PostAsJsonAsync(Url(workspace), Check($"Check {i}"))));
        Assert.Equal(3, answers.Count(a => a.IsSuccessStatusCode));
    }
}
