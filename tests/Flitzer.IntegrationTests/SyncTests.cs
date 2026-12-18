using System.Net;
using System.Net.Http.Json;
using Flitzer.Application;
using Flitzer.Domain;
using Flitzer.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Flitzer.IntegrationTests;

public class SyncTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static string Url(Guid workspace, string rest = "/sync") => $"/api/v1/workspaces/{workspace}{rest}";

    private static object Change(Guid id, string kind, int baseVersion, string name, Guid? parent = null,
        string content = "{}", bool deleted = false, int position = 0) =>
        new { id, kind, baseVersion, parentId = parent, name, position, content, deleted };

    private static async Task<IReadOnlyList<ChangeResult>> Push(TestUser user, Guid workspace, params object[] changes) =>
        (await user.Client.PostAsync<PushResponse>(Url(workspace), new { changes })).Results;

    private static Task<PullResponse> Pull(TestUser user, Guid workspace, long since = 0) =>
        user.Client.GetAsync<PullResponse>(Url(workspace, $"/sync?since={since}"));

    private async Task<(TestUser Owner, Guid Workspace)> TeamAsync()
    {
        var owner = await api.UserAsync("Owner");
        return (owner, (await owner.WorkspaceAsync()).Id);
    }

    [Fact]
    public async Task Members_pull_what_others_pushed_and_only_what_is_new()
    {
        var (owner, workspace) = await TeamAsync();
        var editor = await owner.AddMemberAsync(workspace);
        Guid collection = Guid.NewGuid(), folder = Guid.NewGuid(), request = Guid.NewGuid();

        var results = await Push(owner, workspace,
            Change(collection, "collection", 0, "Shop"),
            Change(folder, "folder", 0, "Orders", collection),
            Change(request, "request", 0, "List", folder, "{\"definition\":{}}"));
        Assert.All(results, r => Assert.Equal(ChangeStatus.Applied, r.Status));

        var first = await Pull(editor, workspace);
        Assert.Equal([collection, folder, request], first.Items.Select(i => i.Id));
        Assert.False(first.HasMore);
        Assert.Empty((await Pull(editor, workspace, first.Cursor)).Items);

        await Push(editor, workspace, Change(request, "request", 1, "List all", folder, "{\"definition\":{}}"));
        var next = await Pull(owner, workspace, first.Cursor);
        Assert.Equal(("List all", 2), (Assert.Single(next.Items).Name, next.Items[0].Version));
    }

    [Fact]
    public async Task A_change_from_an_old_version_is_a_conflict_but_a_repeat_is_not()
    {
        var (owner, workspace) = await TeamAsync();
        var id = Guid.NewGuid();
        await Push(owner, workspace, Change(id, "collection", 0, "One"));
        await Push(owner, workspace, Change(id, "collection", 1, "Two"));

        var stale = Assert.Single(await Push(owner, workspace, Change(id, "collection", 1, "Mine")));
        Assert.Equal((ChangeStatus.Conflict, "Two", 2), (stale.Status, stale.Current!.Name, stale.Current.Version));
        // The answer to "Two" could have been lost: sending it again changes nothing.
        var repeat = Assert.Single(await Push(owner, workspace, Change(id, "collection", 1, "Two")));
        Assert.Equal((ChangeStatus.Applied, 2), (repeat.Status, repeat.Current!.Version));
        // Choosing one's own version means naming the version it replaces.
        var mine = Assert.Single(await Push(owner, workspace, Change(id, "collection", 2, "Mine")));
        Assert.Equal((ChangeStatus.Applied, 3), (mine.Status, mine.Current!.Version));
    }

    [Fact]
    public async Task Of_many_simultaneous_edits_of_one_version_exactly_one_wins()
    {
        var (owner, workspace) = await TeamAsync();
        var id = Guid.NewGuid();
        await Push(owner, workspace, Change(id, "collection", 0, "Start"));

        var answers = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(i => Push(owner, workspace, Change(id, "collection", 1, $"Edit {i}"))));

        Assert.Equal(1, answers.Count(a => a[0].Status == ChangeStatus.Applied));
        Assert.Equal(7, answers.Count(a => a[0].Status == ChangeStatus.Conflict));
    }

    [Fact]
    public async Task Simultaneous_pushes_never_reuse_a_change_number()
    {
        var (owner, workspace) = await TeamAsync();
        await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(i => Push(owner, workspace, Change(Guid.NewGuid(), "collection", 0, $"C{i}"))));

        var seqs = await api.DbAsync(db => db.Items.Where(i => i.WorkspaceId == workspace).Select(i => i.Seq).ToListAsync());
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), seqs.Order());
    }

    [Fact]
    public async Task Deleting_a_collection_deletes_what_is_inside_and_says_so_to_others()
    {
        var (owner, workspace) = await TeamAsync();
        Guid collection = Guid.NewGuid(), request = Guid.NewGuid();
        await Push(owner, workspace, Change(collection, "collection", 0, "C"), Change(request, "request", 0, "R", collection));
        var before = await Pull(owner, workspace);

        await Push(owner, workspace, Change(collection, "collection", 1, "C", deleted: true));

        var after = await Pull(owner, workspace, before.Cursor);
        Assert.Equal(2, after.Items.Count);
        Assert.All(after.Items, i => Assert.True(i.Deleted));
        // Editing what someone else deleted is a conflict, and new things cannot go inside it.
        var edit = Assert.Single(await Push(owner, workspace, Change(request, "request", 1, "R2", collection)));
        Assert.Equal((ChangeStatus.Conflict, true), (edit.Status, edit.Current!.Deleted));
        var child = Assert.Single(await Push(owner, workspace, Change(Guid.NewGuid(), "request", 0, "New", collection)));
        Assert.Equal((ChangeStatus.Rejected, "parent_missing"), (child.Status, child.Code));
    }

    [Fact]
    public async Task Refuses_items_in_impossible_places_or_with_unreadable_content()
    {
        var (owner, workspace) = await TeamAsync();
        Guid collection = Guid.NewGuid(), a = Guid.NewGuid(), b = Guid.NewGuid();
        await Push(owner, workspace, Change(collection, "collection", 0, "C"),
            Change(a, "folder", 0, "A", collection), Change(b, "folder", 0, "B", a));

        var results = await Push(owner, workspace,
            Change(a, "folder", 1, "A", b),
            Change(Guid.NewGuid(), "request", 0, "R"),
            Change(Guid.NewGuid(), "collection", 0, "C2", collection),
            Change(Guid.NewGuid(), "request", 0, "R", collection, "not json"),
            Change(a, "request", 1, "A", collection));

        Assert.Equal(["invalid_parent", "invalid_parent", "invalid_parent", "invalid_item", "wrong_kind"],
            results.Select(r => r.Code));
    }

    [Fact]
    public async Task Roles_are_enforced_on_every_change_and_outsiders_see_nothing()
    {
        var (owner, workspace) = await TeamAsync();
        var viewer = await owner.AddMemberAsync(workspace, "viewer");
        var editor = await owner.AddMemberAsync(workspace);
        var stranger = await api.UserAsync();
        var id = Guid.NewGuid();
        await Push(owner, workspace, Change(id, "collection", 0, "C"));
        await owner.Client.PutAsJsonAsync(Url(workspace, "/settings"),
            new { name = "Team", description = "", editorsManageEnvironments = false, invitationDays = 7 });

        var denied = Assert.Single(await Push(viewer, workspace, Change(id, "collection", 1, "Hacked")));
        Assert.Equal((ChangeStatus.Rejected, "not_permitted"), (denied.Status, denied.Code));
        Assert.Single((await Pull(viewer, workspace)).Items);
        var mixed = await Push(editor, workspace,
            Change(id, "collection", 1, "Edited"), Change(Guid.NewGuid(), "environment", 0, "Prod"));
        Assert.Equal([ChangeStatus.Applied, ChangeStatus.Rejected], mixed.Select(r => r.Status));

        foreach (var response in new[]
        {
            await stranger.Client.GetAsync(Url(workspace, "/sync?since=0")),
            await stranger.Client.PostAsJsonAsync(Url(workspace), new { changes = new[] { Change(id, "collection", 2, "x") } }),
            await stranger.Client.GetAsync(Url(workspace, $"/items/{id}/versions")),
            await stranger.Client.GetAsync(Url(workspace, "/activity")),
        })
        {
            await response.IsProblemAsync(HttpStatusCode.NotFound);
        }

        // The same id in the stranger's own workspace is a different thing.
        var own = (await stranger.WorkspaceAsync()).Id;
        Assert.Equal(ChangeStatus.Applied, (await Push(stranger, own, Change(id, "collection", 0, "Mine")))[0].Status);
        Assert.Equal("Edited", (await Pull(owner, workspace)).Items.Single().Name);
    }

    [Fact]
    public async Task Keeps_versions_and_shows_members_the_activity()
    {
        var (owner, workspace) = await TeamAsync();
        var editor = await owner.AddMemberAsync(workspace);
        var id = Guid.NewGuid();
        await Push(owner, workspace, Change(id, "collection", 0, "First"));
        await Push(editor, workspace, Change(id, "collection", 1, "Second"));

        var versions = await editor.Client.GetAsync<List<VersionResponse>>(Url(workspace, $"/items/{id}/versions"));
        Assert.Equal([("Second", "editor"), ("First", "Owner")], versions.Select(v => (v.Name, v.ChangedByName)));
        var activity = await editor.Client.GetAsync<List<ActivityResponse>>(Url(workspace, "/activity"));
        Assert.Equal(["collection.updated", "collection.created", "invitation.accepted", "workspace.created"],
            activity.Select(a => a.Action));
    }

    [Fact]
    public async Task The_earlier_collection_endpoints_show_the_same_items()
    {
        var (owner, workspace) = await TeamAsync();
        var id = Guid.NewGuid();
        await Push(owner, workspace, Change(id, "collection", 0, "Synced", content: "{\"description\":\"d\",\"variables\":[]}"));

        var listed = Assert.Single(await owner.Client.GetAsync<List<SharedItemResponse>>(Url(workspace, "/collections")));
        Assert.Equal((id, "d"), (listed.Id, listed.Description));
        await owner.Client.PutAsJsonAsync(Url(workspace, $"/collections/{id}"),
            new { name = "Renamed", description = "e", version = 1 });
        var pulled = (await Pull(owner, workspace)).Items.Single();
        Assert.Equal(("Renamed", 2), (pulled.Name, pulled.Version));
        Assert.Contains("\"variables\"", pulled.Content);
    }

    [Fact]
    public async Task Tells_current_members_that_something_changed()
    {
        var (owner, workspace) = await TeamAsync();
        var member = await owner.AddMemberAsync(workspace);
        var stranger = await api.UserAsync();
        var heard = new List<Guid>();
        var other = new List<Guid>();

        async Task<HubConnection> Listen(TestUser user, List<Guid> into)
        {
            var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(api.Server.BaseAddress, "hubs/workspaces"), options =>
                {
                    options.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                    options.Transports = HttpTransportType.LongPolling;
                    options.AccessTokenProvider = () => Task.FromResult<string?>(user.Tokens.AccessToken);
                })
                .Build();
            connection.On<Guid>("changed", into.Add);
            await connection.StartAsync();
            return connection;
        }

        async Task Settle(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++)
            {
                await Task.Delay(50);
            }
        }

        await using var listening = await Listen(member, heard);
        await using var outside = await Listen(stranger, other);
        await Push(owner, workspace, Change(Guid.NewGuid(), "collection", 0, "C"));
        await Settle(() => heard.Count > 0);
        Assert.Equal([workspace], heard);

        await owner.Client.DeleteAsync(Url(workspace, $"/members/{member.Id}"));
        heard.Clear();
        await Push(owner, workspace, Change(Guid.NewGuid(), "collection", 0, "After"));
        await Task.Delay(300);
        Assert.Empty(heard);
        Assert.Empty(other);
    }

    [Fact]
    public async Task The_hub_needs_a_signed_in_user()
    {
        var response = await api.Anonymous().PostAsync("/hubs/workspaces/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_migration_keeps_what_was_shared_before_it()
    {
        var (owner, workspace) = await TeamAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        // Another class of tests has its own database, so going back is safe here.
        await migrator.MigrateAsync("Initial");
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO shared_collections (id, workspace_id, name, description, version, created_by, updated_by, created_at, updated_at) VALUES ({id}, {workspace}, 'Old', 'kept', 1, {owner.Id}, {owner.Id}, now(), now())");
        await migrator.MigrateAsync();

        var item = (await Pull(owner, workspace)).Items.Single(i => i.Id == id);
        Assert.Equal((SyncKind.Collection, "Old", 1), (item.Kind, item.Name, item.Version));
        Assert.Contains("kept", item.Content);
    }
}
