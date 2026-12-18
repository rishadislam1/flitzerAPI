using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Flitzer.Application;

/// <summary>
/// Members and invitations. Every change to seats runs in a transaction that first locks the
/// workspace; the database allows only seats 1 to 5, so a sixth member cannot exist either way.
/// </summary>
public class MemberService(
    IAppDb db,
    WorkspaceAccess access,
    Audit audit,
    TimeProvider clock,
    IEmailSender email,
    ILogger<MemberService> log)
{
    public async Task<List<MemberResponse>> ListAsync(Guid userId, Guid workspaceId, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        return await (
            from seat in db.Seats
            join user in db.Users on seat.UserId equals (Guid?)user.Id
            where seat.WorkspaceId == workspaceId
            orderby seat.SeatNo
            select new MemberResponse(user.Id, user.Email!, user.DisplayName, seat.Role, seat.CreatedAt))
            .ToListAsync(ct);
    }

    public Task ChangeRoleAsync(Guid userId, Guid workspaceId, Guid memberId, WorkspaceRole role, CancellationToken ct) =>
        LockedAsync(workspaceId, async () =>
        {
            await access.RequireAsync(userId, workspaceId, Permission.ManageMembers, ct);
            var seat = await SeatAsync(workspaceId, memberId, ct);
            if (seat.Role == WorkspaceRole.Owner || role == WorkspaceRole.Owner)
            {
                throw new ConflictException("use_transfer", "Ownership changes only by transferring it.");
            }

            seat.Role = role;
            audit.Add("member.role_changed", userId, workspaceId, memberId);
        }, ct);

    /// <summary>The owner removes others; anyone but the owner may remove themselves.</summary>
    public Task RemoveAsync(Guid userId, Guid workspaceId, Guid memberId, CancellationToken ct) =>
        LockedAsync(workspaceId, async () =>
        {
            var leaving = memberId == userId;
            await access.RequireAsync(userId, workspaceId,
                leaving ? Permission.ViewWorkspace : Permission.ManageMembers, ct);
            var seat = await SeatAsync(workspaceId, memberId, ct);
            if (seat.Role == WorkspaceRole.Owner)
            {
                throw new ConflictException("owner_cannot_leave", "Transfer ownership before leaving.");
            }

            db.Seats.Remove(seat);
            audit.Add(leaving ? "member.left" : "member.removed", userId, workspaceId, memberId);
        }, ct);

    /// <summary>Another member becomes the owner and the former one an editor.</summary>
    public Task TransferOwnershipAsync(Guid userId, Guid workspaceId, Guid newOwnerId, CancellationToken ct) =>
        LockedAsync(workspaceId, async () =>
        {
            await access.RequireAsync(userId, workspaceId, Permission.ManageWorkspace, ct);
            if (newOwnerId == userId)
            {
                return;
            }

            var next = await SeatAsync(workspaceId, newOwnerId, ct);
            var current = await SeatAsync(workspaceId, userId, ct);
            // Saved in this order: there may never be two owners.
            current.Role = WorkspaceRole.Editor;
            await db.SaveChangesAsync(ct);
            next.Role = WorkspaceRole.Owner;
            audit.Add("workspace.ownership_transferred", userId, workspaceId, newOwnerId);
        }, ct);

    public async Task<List<InvitationResponse>> InvitationsAsync(Guid userId, Guid workspaceId, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ManageMembers, ct);
        var now = clock.GetUtcNow();
        var pending = await db.Invitations
            .Where(i => i.WorkspaceId == workspaceId && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .OrderBy(i => i.CreatedAt)
            .ToListAsync(ct);
        return [.. pending.Select(Response)];
    }

    /// <summary>Reserves a seat for an address. Inviting it again replaces the earlier invitation.</summary>
    public async Task<CreatedInvitationResponse> InviteAsync(Guid userId, Guid workspaceId, InviteRequest request, CancellationToken ct)
    {
        var role = request.Role!.Value;
        if (role == WorkspaceRole.Owner)
        {
            throw new InvalidInputException("invalid_role", "Invite someone as an editor or a viewer.");
        }

        var address = request.Email.Trim();
        var normalized = address.ToUpperInvariant();
        var token = Secrets.NewToken();
        Invitation invitation = null!;
        var workspaceName = "";

        await LockedAsync(workspaceId, async () =>
        {
            var membership = await access.RequireAsync(userId, workspaceId, Permission.ManageMembers, ct);
            var now = clock.GetUtcNow();
            if (await (from seat in db.Seats
                       join user in db.Users on seat.UserId equals (Guid?)user.Id
                       where seat.WorkspaceId == workspaceId && user.NormalizedEmail == normalized
                       select seat).AnyAsync(ct))
            {
                throw new ConflictException("already_member", "That person is already a member.");
            }

            await ReleaseAsync(workspaceId, normalized, now, ct);
            var taken = await db.Seats.Where(s => s.WorkspaceId == workspaceId).Select(s => s.SeatNo).ToListAsync(ct);
            var free = Seats.FirstFree(taken) ?? throw new ConflictException("workspace_full",
                $"A workspace has at most {Seats.Limit} members, counting pending invitations.");

            invitation = new Invitation
            {
                WorkspaceId = workspaceId,
                Email = normalized,
                Role = role,
                TokenHash = Secrets.Hash(token),
                InvitedBy = userId,
                CreatedAt = now,
                ExpiresAt = now.AddDays(membership.Workspace.InvitationDays),
            };
            db.Invitations.Add(invitation);
            db.Seats.Add(new WorkspaceSeat
            {
                WorkspaceId = workspaceId,
                SeatNo = free,
                InvitationId = invitation.Id,
                Role = role,
                CreatedAt = now,
            });
            audit.Add("invitation.created", userId, workspaceId, invitation.Id);
            workspaceName = membership.Workspace.Name;
        }, ct);

        var sent = await SendInvitationAsync(userId, address, workspaceName, token, invitation.ExpiresAt);
        return new CreatedInvitationResponse(Response(invitation), token, sent);
    }

    /// <summary>
    /// The invitation stands whether or not this works: the inviter also has the code. It is not tied
    /// to the request, so closing the app does not stop it.
    /// </summary>
    private async Task<bool> SendInvitationAsync(
        Guid inviterId, string address, string workspace, string token, DateTimeOffset expires)
    {
        if (!email.Available)
        {
            return false;
        }

        try
        {
            var inviter = await db.Users.Where(u => u.Id == inviterId).Select(u => u.DisplayName).SingleAsync();
            var mail = InvitationMail.Write(inviter, workspace, address, token, expires);
            await email.SendAsync(address, mail.Subject, mail.Body, CancellationToken.None);
            return true;
        }
#pragma warning disable CA1031 // Any failure of the mail service must leave the invitation in place.
        catch (Exception error)
#pragma warning restore CA1031
        {
            log.LogWarning("An invitation email could not be sent: {Reason}", error.Message);
            return false;
        }
    }

    public Task RevokeAsync(Guid userId, Guid workspaceId, Guid invitationId, CancellationToken ct) =>
        LockedAsync(workspaceId, async () =>
        {
            await access.RequireAsync(userId, workspaceId, Permission.ManageMembers, ct);
            var invitation = await db.Invitations.SingleOrDefaultAsync(
                i => i.Id == invitationId && i.WorkspaceId == workspaceId && i.AcceptedAt == null && i.RevokedAt == null, ct)
                ?? throw new NotFoundException();
            invitation.RevokedAt = clock.GetUtcNow();
            db.Seats.RemoveRange(await db.Seats
                .Where(s => s.WorkspaceId == workspaceId && s.InvitationId == invitationId)
                .ToListAsync(ct));
            audit.Add("invitation.revoked", userId, workspaceId, invitationId);
        }, ct);

    /// <summary>
    /// Takes the reserved seat. It needs both the token and an account with the invited address,
    /// and it works once.
    /// </summary>
    public async Task<Guid> AcceptAsync(Guid userId, string token, CancellationToken ct)
    {
        var hash = Secrets.Hash(token);
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        var invalid = new NotFoundException("This invitation is not valid for your account.");
        var workspaceId = await db.Invitations
            .Where(i => i.TokenHash == hash && i.Email == user.NormalizedEmail)
            .Select(i => (Guid?)i.WorkspaceId)
            .SingleOrDefaultAsync(ct) ?? throw invalid;

        await LockedAsync(workspaceId, async () =>
        {
            var now = clock.GetUtcNow();
            var invitation = await db.Invitations.SingleAsync(i => i.TokenHash == hash, ct);
            if (!invitation.IsPending(now)
                || !await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.DeletedAt == null, ct))
            {
                throw invalid;
            }

            var seat = await db.Seats.SingleAsync(s => s.WorkspaceId == workspaceId && s.InvitationId == invitation.Id, ct);
            seat.InvitationId = null;
            seat.UserId = userId;
            seat.CreatedAt = now;
            invitation.AcceptedAt = now;
            audit.Add("invitation.accepted", userId, workspaceId, invitation.Id);
        }, ct);

        return workspaceId;
    }

    /// <summary>Invitations that ran out, and any earlier one to this address, give up their seats.</summary>
    private async Task ReleaseAsync(Guid workspaceId, string email, DateTimeOffset now, CancellationToken ct)
    {
        var stale = await db.Invitations
            .Where(i => i.WorkspaceId == workspaceId && i.AcceptedAt == null && i.RevokedAt == null
                && (i.ExpiresAt <= now || i.Email == email))
            .ToListAsync(ct);
        foreach (var old in stale)
        {
            old.RevokedAt = now;
        }

        var ids = stale.Select(i => (Guid?)i.Id).ToList();
        db.Seats.RemoveRange(await db.Seats
            .Where(s => s.WorkspaceId == workspaceId && ids.Contains(s.InvitationId))
            .ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }

    private Task LockedAsync(Guid workspaceId, Func<Task> work, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            await db.LockWorkspaceAsync(workspaceId, ct);
            await work();
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    private async Task<WorkspaceSeat> SeatAsync(Guid workspaceId, Guid memberId, CancellationToken ct) =>
        await db.Seats.SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.UserId == memberId, ct)
        ?? throw new NotFoundException("There is no such member.");

    private static InvitationResponse Response(Invitation i) =>
        new(i.Id, i.Email.ToLowerInvariant(), i.Role, i.CreatedAt, i.ExpiresAt);
}
