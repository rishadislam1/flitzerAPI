using Flitzer.Application;
using Flitzer.Domain;

namespace Flitzer.Tests;

public class DomainTests
{
    [Theory]
    [InlineData(new int[0], 1)]
    [InlineData(new[] { 1, 2, 4 }, 3)]
    [InlineData(new[] { 2, 3, 4, 5 }, 1)]
    [InlineData(new[] { 1, 2, 3, 4, 5 }, null)]
    public void The_lowest_free_seat_of_five_is_used(int[] taken, int? expected) =>
        Assert.Equal(expected, Seats.FirstFree(taken));

    [Fact]
    public void The_owner_may_do_everything() =>
        Assert.Equal(Enum.GetValues<Permission>(), Permissions.For(WorkspaceRole.Owner, false));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Editors_manage_environments_only_when_the_workspace_says_so(bool allowed)
    {
        var permissions = Permissions.For(WorkspaceRole.Editor, allowed);
        Assert.Contains(Permission.ManageCollections, permissions);
        Assert.Equal(allowed, permissions.Contains(Permission.ManageEnvironments));
        Assert.DoesNotContain(Permission.ManageMembers, permissions);
        Assert.DoesNotContain(Permission.ViewAudit, permissions);
    }

    [Fact]
    public void Viewers_only_view() =>
        Assert.Equal([Permission.ViewWorkspace], Permissions.For(WorkspaceRole.Viewer, true));

    [Fact]
    public void An_invitation_is_pending_until_used_revoked_or_expired()
    {
        var now = DateTimeOffset.UtcNow;
        Invitation Make() => new() { Email = "A@B.C", TokenHash = "x", ExpiresAt = now.AddDays(1) };

        Assert.True(Make().IsPending(now));
        Assert.False(Make().IsPending(now.AddDays(1)));
        var accepted = Make();
        accepted.AcceptedAt = now;
        Assert.False(accepted.IsPending(now));
        var revoked = Make();
        revoked.RevokedAt = now;
        Assert.False(revoked.IsPending(now));
    }

    [Fact]
    public void Tokens_are_long_random_and_stored_as_a_hash()
    {
        var token = Secrets.NewToken();
        Assert.Equal(43, token.Length);
        Assert.NotEqual(token, Secrets.NewToken());
        Assert.Equal(64, Secrets.Hash(token).Length);
        Assert.Equal(Secrets.Hash(token), Secrets.Hash(token));
        Assert.DoesNotContain(token, Secrets.Hash(token));
    }
}
