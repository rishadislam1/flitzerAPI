using System.Net;
using System.Net.Http.Json;
using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Flitzer.IntegrationTests;

public class WorkspaceTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static string Url(Guid workspace, string rest = "") => $"/api/v1/workspaces/{workspace}{rest}";

    [Fact]
    public async Task The_creator_owns_the_workspace()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        Assert.Equal((WorkspaceRole.Owner, 1, 5), (workspace.Role, workspace.SeatsUsed, workspace.SeatLimit));
        Assert.Equal(Enum.GetValues<Permission>(), workspace.Permissions);
        Assert.Single(await owner.Client.GetAsync<List<WorkspaceResponse>>("/api/v1/workspaces"));
    }

    [Fact]
    public async Task People_outside_a_workspace_cannot_tell_that_it_exists()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var stranger = await api.UserAsync();
        var client = stranger.Client;

        foreach (var response in new[]
        {
            await client.GetAsync(Url(workspace.Id)),
            await client.GetAsync(Url(workspace.Id, "/members")),
            await client.GetAsync(Url(workspace.Id, "/invitations")),
            await client.GetAsync(Url(workspace.Id, "/audit")),
            await client.GetAsync(Url(workspace.Id, "/collections")),
            await client.GetAsync(Url(workspace.Id, "/environments")),
            await client.PostAsJsonAsync(Url(workspace.Id, "/collections"), new { name = "x" }),
            await client.PostAsJsonAsync(Url(workspace.Id, "/invitations"), new { email = stranger.Email, role = "editor" }),
            await client.PostAsJsonAsync(Url(workspace.Id, "/transfer-ownership"), new { userId = stranger.Id }),
            await client.DeleteAsync(Url(workspace.Id, $"/members/{owner.Id}")),
            await client.DeleteAsync(Url(workspace.Id)),
        })
        {
            await response.IsProblemAsync(HttpStatusCode.NotFound, "not_found");
        }

        Assert.Empty(await client.GetAsync<List<WorkspaceResponse>>("/api/v1/workspaces"));
    }

    [Fact]
    public async Task Never_has_more_than_five_even_when_invitations_arrive_together()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            owner.Client.PostAsJsonAsync(Url(workspace.Id, "/invitations"),
                new { email = $"p{i}@example.test", role = "viewer" })));

        Assert.Equal(4, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        foreach (var refused in answers.Where(a => a.StatusCode != HttpStatusCode.Created))
        {
            await refused.IsProblemAsync(HttpStatusCode.Conflict, "workspace_full");
        }

        Assert.Equal(5, (await owner.Client.GetAsync<WorkspaceResponse>(Url(workspace.Id))).SeatsUsed);
    }

    [Fact]
    public async Task The_database_itself_refuses_a_sixth_seat_and_a_second_owner()
    {
        var owner = await api.UserAsync();
        var other = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();

        async Task<string?> Insert(int seat, string role)
        {
            try
            {
                await api.DbAsync(db => db.Database.ExecuteSqlAsync(
                    $"INSERT INTO workspace_seats (workspace_id, seat_no, user_id, role, created_at) VALUES ({workspace.Id}, {seat}, {other.Id}, {role}, now())"));
                return null;
            }
            catch (PostgresException refused)
            {
                return refused.ConstraintName;
            }
        }

        Assert.Equal("ck_seats_number", await Insert(6, "Viewer"));
        Assert.Equal("ux_seats_owner", await Insert(2, "Owner"));
    }

    [Fact]
    public async Task An_invitation_works_once_and_only_for_the_invited_address()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var invited = await api.UserAsync();
        var other = await api.UserAsync();
        var invitation = await owner.InviteAsync(workspace.Id, invited.Email.ToUpperInvariant(), "viewer");
        var body = new { token = invitation.Token };

        await (await other.Client.PostAsJsonAsync("/api/v1/invitations/accept", body))
            .IsProblemAsync(HttpStatusCode.NotFound);
        var joined = await invited.Client.PostAsync<WorkspaceResponse>("/api/v1/invitations/accept", body);
        Assert.Equal((WorkspaceRole.Viewer, 2), (joined.Role, joined.SeatsUsed));
        await (await invited.Client.PostAsJsonAsync("/api/v1/invitations/accept", body))
            .IsProblemAsync(HttpStatusCode.NotFound);
        await (await owner.Client.PostAsJsonAsync(Url(workspace.Id, "/invitations"), new { email = invited.Email, role = "editor" }))
            .IsProblemAsync(HttpStatusCode.Conflict, "already_member");
        await (await owner.Client.PostAsJsonAsync(Url(workspace.Id, "/invitations"), new { email = "x@example.test", role = "owner" }))
            .IsProblemAsync(HttpStatusCode.BadRequest, "invalid_role");

        var stored = await api.DbAsync(db => db.Invitations.Select(i => i.TokenHash).ToListAsync());
        Assert.DoesNotContain(invitation.Token, stored);
    }

    [Fact]
    public async Task Revoked_replaced_and_expired_invitations_stop_working_and_free_their_seat()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var invited = await api.UserAsync();
        Task<HttpResponseMessage> Accept(string token) =>
            invited.Client.PostAsJsonAsync("/api/v1/invitations/accept", new { token });
        async Task<int> Used() => (await owner.Client.GetAsync<WorkspaceResponse>(Url(workspace.Id))).SeatsUsed;

        var revoked = await owner.InviteAsync(workspace.Id, invited.Email);
        var removed = await owner.Client.DeleteAsync(Url(workspace.Id, $"/invitations/{revoked.Invitation.Id}"));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(1, await Used());
        await (await Accept(revoked.Token)).IsProblemAsync(HttpStatusCode.NotFound);

        var first = await owner.InviteAsync(workspace.Id, invited.Email);
        var second = await owner.InviteAsync(workspace.Id, invited.Email);
        Assert.Equal(2, await Used());
        await (await Accept(first.Token)).IsProblemAsync(HttpStatusCode.NotFound);

        for (var i = 0; i < 3; i++)
        {
            await owner.InviteAsync(workspace.Id, $"q{i}@example.test");
        }

        Assert.Equal(5, await Used());
        api.Clock.Ahead = TimeSpan.FromDays(8);
        try
        {
            await (await Accept(second.Token)).IsProblemAsync(HttpStatusCode.NotFound);
            Assert.Empty(await owner.Client.GetAsync<List<InvitationResponse>>(Url(workspace.Id, "/invitations")));
            // The expired ones give their seats up to a new invitation.
            await owner.InviteAsync(workspace.Id, "late@example.test");
            Assert.Equal(2, await Used());
        }
        finally
        {
            api.Clock.Ahead = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task Roles_decide_what_members_may_do()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var editor = await owner.AddMemberAsync(workspace.Id, "editor");
        var viewer = await owner.AddMemberAsync(workspace.Id, "viewer");

        foreach (var member in new[] { editor, viewer })
        {
            Assert.Equal(3, (await member.Client.GetAsync<List<MemberResponse>>(Url(workspace.Id, "/members"))).Count);
            foreach (var response in new[]
            {
                await member.Client.PostAsJsonAsync(Url(workspace.Id, "/invitations"), new { email = "z@example.test", role = "viewer" }),
                await member.Client.PutAsJsonAsync(Url(workspace.Id, $"/members/{owner.Id}"), new { role = "viewer" }),
                await member.Client.DeleteAsync(Url(workspace.Id, $"/members/{owner.Id}")),
                await member.Client.PostAsJsonAsync(Url(workspace.Id, "/transfer-ownership"), new { userId = member.Id }),
                await member.Client.GetAsync(Url(workspace.Id, "/audit")),
                await member.Client.DeleteAsync(Url(workspace.Id)),
            })
            {
                await response.IsProblemAsync(HttpStatusCode.Forbidden, "not_permitted");
            }
        }

        await (await viewer.Client.PostAsJsonAsync(Url(workspace.Id, "/collections"), new { name = "x" }))
            .IsProblemAsync(HttpStatusCode.Forbidden);

        // A new role counts from the next request, with the same token.
        var changed = await owner.Client.PutAsJsonAsync(Url(workspace.Id, $"/members/{viewer.Id}"), new { role = "editor" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        await viewer.Client.PostAsync<SharedItemResponse>(Url(workspace.Id, "/collections"), new { name = "Now allowed" },
            HttpStatusCode.Created);
    }

    [Fact]
    public async Task Removed_members_lose_access_at_once_and_members_may_leave()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var removed = await owner.AddMemberAsync(workspace.Id);
        var leaving = await owner.AddMemberAsync(workspace.Id, "viewer");

        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.Client.DeleteAsync(Url(workspace.Id, $"/members/{removed.Id}"))).StatusCode);
        await (await removed.Client.GetAsync(Url(workspace.Id))).IsProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NoContent,
            (await leaving.Client.DeleteAsync(Url(workspace.Id, $"/members/{leaving.Id}"))).StatusCode);
        await (await owner.Client.DeleteAsync(Url(workspace.Id, $"/members/{owner.Id}")))
            .IsProblemAsync(HttpStatusCode.Conflict, "owner_cannot_leave");
        Assert.Equal(1, (await owner.Client.GetAsync<WorkspaceResponse>(Url(workspace.Id))).SeatsUsed);
    }

    [Fact]
    public async Task Ownership_is_transferred_not_assigned()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var next = await owner.AddMemberAsync(workspace.Id, "viewer");
        await (await owner.Client.PutAsJsonAsync(Url(workspace.Id, $"/members/{next.Id}"), new { role = "owner" }))
            .IsProblemAsync(HttpStatusCode.Conflict, "use_transfer");

        var done = await owner.Client.PostAsJsonAsync(Url(workspace.Id, "/transfer-ownership"), new { userId = next.Id });
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Equal(WorkspaceRole.Owner, (await next.Client.GetAsync<WorkspaceResponse>(Url(workspace.Id))).Role);
        Assert.Equal(WorkspaceRole.Editor, (await owner.Client.GetAsync<WorkspaceResponse>(Url(workspace.Id))).Role);
        var events = await next.Client.GetAsync<List<AuditEventResponse>>(Url(workspace.Id, "/audit"));
        Assert.Equal("workspace.ownership_transferred", events[0].Action);
        Assert.Contains(events, e => e.Action == "invitation.accepted");
    }

    [Fact]
    public async Task Settings_are_checked_and_enforced()
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var editor = await owner.AddMemberAsync(workspace.Id);
        object Settings(int days) => new { name = "Renamed", description = "", editorsManageEnvironments = false, invitationDays = days };

        await (await owner.Client.PutAsJsonAsync(Url(workspace.Id, "/settings"), Settings(31)))
            .IsProblemAsync(HttpStatusCode.BadRequest);
        await (await editor.Client.PutAsJsonAsync(Url(workspace.Id, "/settings"), Settings(3)))
            .IsProblemAsync(HttpStatusCode.Forbidden);
        var saved = await (await owner.Client.PutAsJsonAsync(Url(workspace.Id, "/settings"), Settings(3)))
            .ReadAsync<WorkspaceResponse>();
        Assert.Equal(("Renamed", 3), (saved.Name, saved.InvitationDays));

        await (await editor.Client.PostAsJsonAsync(Url(workspace.Id, "/environments"), new { name = "Prod" }))
            .IsProblemAsync(HttpStatusCode.Forbidden);
        var invitation = await owner.InviteAsync(workspace.Id, "later@example.test");
        Assert.Equal(3, (invitation.Invitation.ExpiresAt - invitation.Invitation.CreatedAt).TotalDays, 3);
    }

    [Theory]
    [InlineData("collections")]
    [InlineData("environments")]
    public async Task Shares_names_with_versions_so_an_old_copy_cannot_overwrite(string kind)
    {
        var owner = await api.UserAsync();
        var workspace = await owner.WorkspaceAsync();
        var elsewhere = await owner.WorkspaceAsync("Other");
        var viewer = await owner.AddMemberAsync(workspace.Id, "viewer");
        var item = await owner.Client.PostAsync<SharedItemResponse>(Url(workspace.Id, $"/{kind}"),
            new { name = "First", description = "d" }, HttpStatusCode.Created);
        Assert.Equal(1, item.Version);

        object Change(string name, int version) => new { name, description = "", version };
        var url = Url(workspace.Id, $"/{kind}/{item.Id}");
        var changed = await (await owner.Client.PutAsJsonAsync(url, Change("Second", 1))).ReadAsync<SharedItemResponse>();
        Assert.Equal(("Second", 2), (changed.Name, changed.Version));
        await (await owner.Client.PutAsJsonAsync(url, Change("Stale", 1)))
            .IsProblemAsync(HttpStatusCode.Conflict, "version_conflict");
        // The id is only found inside its own workspace.
        await (await owner.Client.PutAsJsonAsync(Url(elsewhere.Id, $"/{kind}/{item.Id}"), Change("x", 2)))
            .IsProblemAsync(HttpStatusCode.NotFound);

        Assert.Single(await viewer.Client.GetAsync<List<SharedItemResponse>>(Url(workspace.Id, $"/{kind}")));
        await (await viewer.Client.DeleteAsync(url)).IsProblemAsync(HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
        Assert.Empty(await owner.Client.GetAsync<List<SharedItemResponse>>(Url(workspace.Id, $"/{kind}")));
    }

    [Fact]
    public async Task Organizations_group_workspaces_of_their_owner_only()
    {
        var owner = await api.UserAsync();
        var stranger = await api.UserAsync();
        var organization = await owner.Client.PostAsync<OrganizationResponse>("/api/v1/organizations",
            new { name = "Acme" }, HttpStatusCode.Created);
        var url = $"/api/v1/organizations/{organization.Id}";

        await (await stranger.Client.GetAsync(url)).IsProblemAsync(HttpStatusCode.NotFound);
        await (await stranger.Client.PostAsJsonAsync("/api/v1/workspaces", new { name = "x", organizationId = organization.Id }))
            .IsProblemAsync(HttpStatusCode.NotFound);
        var renamed = await (await owner.Client.PutAsJsonAsync(url, new { name = "Acme Ltd" }))
            .ReadAsync<OrganizationResponse>();
        Assert.Equal("Acme Ltd", renamed.Name);

        var workspace = await owner.Client.PostAsync<WorkspaceResponse>("/api/v1/workspaces",
            new { name = "x", organizationId = organization.Id }, HttpStatusCode.Created);
        await (await owner.Client.DeleteAsync(url)).IsProblemAsync(HttpStatusCode.Conflict, "organization_not_empty");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(Url(workspace.Id))).StatusCode);
        await (await owner.Client.GetAsync(Url(workspace.Id))).IsProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
    }
}
