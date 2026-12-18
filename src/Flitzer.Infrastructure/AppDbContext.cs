using Flitzer.Application;
using Flitzer.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Infrastructure;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityUserContext<AppUser, Guid>(options), IAppDb
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceSeat> Seats => Set<WorkspaceSeat>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<SyncItem> Items => Set<SyncItem>();
    public DbSet<ItemRevision> Revisions => Set<ItemRevision>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ApiMonitor> Monitors => Set<ApiMonitor>();
    public DbSet<MonitorRun> Runs => Set<MonitorRun>();
    public DbSet<AlertDelivery> Deliveries => Set<AlertDelivery>();

    public async Task<Guid?> ClaimRunAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        var claimed = await Database.SqlQuery<Guid>($"""
            UPDATE monitor_runs SET status = 'Running', started_at = {now}, lease_until = {leaseUntil}
            WHERE id = (SELECT id FROM monitor_runs WHERE status = 'Queued'
                        ORDER BY queued_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING id
            """).ToListAsync(cancellationToken);
        return claimed.Count == 0 ? null : claimed[0];
    }

    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        var result = await work();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT 1 FROM workspaces WHERE id = {workspaceId} FOR UPDATE", cancellationToken);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(user =>
        {
            user.ToTable("users");
            user.Property(u => u.DisplayName).HasMaxLength(Limits.Name);
            // One account per address, even when two registrations arrive together.
            user.HasIndex(u => u.NormalizedEmail).HasDatabaseName("EmailIndex").IsUnique();
        });
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");

        builder.Entity<Organization>(organization =>
        {
            organization.ToTable("organizations");
            organization.Property(o => o.Name).HasMaxLength(Limits.Name);
            organization.HasOne<AppUser>().WithMany().HasForeignKey(o => o.OwnerId);
        });

        builder.Entity<Workspace>(workspace =>
        {
            workspace.ToTable("workspaces", t =>
                t.HasCheckConstraint("ck_workspaces_invitation_days", "invitation_days BETWEEN 1 AND 30"));
            workspace.Property(w => w.Name).HasMaxLength(Limits.Name);
            workspace.Property(w => w.Description).HasMaxLength(Limits.Description);
            // A deleted workspace keeps its row, so removing its organization must not remove it.
            workspace.HasOne<Organization>().WithMany().HasForeignKey(w => w.OrganizationId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<WorkspaceSeat>(seat =>
        {
            // These constraints are the member limit: there are only five primary keys per workspace.
            seat.ToTable("workspace_seats", t =>
            {
                t.HasCheckConstraint("ck_seats_number", $"seat_no BETWEEN 1 AND {Flitzer.Domain.Seats.Limit}");
                t.HasCheckConstraint("ck_seats_holder", "(user_id IS NULL) <> (invitation_id IS NULL)");
                t.HasCheckConstraint("ck_seats_owner", "role <> 'Owner' OR user_id IS NOT NULL");
            });
            seat.HasKey(s => new { s.WorkspaceId, s.SeatNo });
            seat.Property(s => s.SeatNo).ValueGeneratedNever();
            seat.HasOne<Workspace>().WithMany().HasForeignKey(s => s.WorkspaceId);
            seat.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId);
            seat.HasOne<Invitation>().WithMany().HasForeignKey(s => s.InvitationId);
            seat.HasIndex(s => new { s.WorkspaceId, s.UserId }, "ux_seats_user")
                .IsUnique().HasFilter("user_id IS NOT NULL");
            seat.HasIndex(s => s.WorkspaceId, "ux_seats_owner").IsUnique().HasFilter("role = 'Owner'");
        });

        builder.Entity<Invitation>(invitation =>
        {
            invitation.ToTable("invitations");
            invitation.Property(i => i.Email).HasMaxLength(Limits.Email);
            invitation.Property(i => i.TokenHash).HasMaxLength(64);
            invitation.HasIndex(i => i.TokenHash).IsUnique();
            invitation.HasIndex(i => new { i.WorkspaceId, i.Email })
                .IsUnique().HasFilter("accepted_at IS NULL AND revoked_at IS NULL");
            invitation.HasOne<Workspace>().WithMany().HasForeignKey(i => i.WorkspaceId);
            invitation.HasOne<AppUser>().WithMany().HasForeignKey(i => i.InvitedBy);
        });

        builder.Entity<SyncItem>(item =>
        {
            item.ToTable("sync_items");
            item.HasKey(i => new { i.WorkspaceId, i.Id });
            item.Property(i => i.Id).ValueGeneratedNever();
            item.Property(i => i.Name).HasMaxLength(Limits.ItemName);
            item.Property(i => i.Version).IsConcurrencyToken();
            item.HasIndex(i => new { i.WorkspaceId, i.Seq });
            item.HasOne<Workspace>().WithMany().HasForeignKey(i => i.WorkspaceId);
        });

        builder.Entity<ItemRevision>(revision =>
        {
            revision.ToTable("item_revisions");
            revision.HasKey(r => new { r.WorkspaceId, r.ItemId, r.Version });
            revision.Property(r => r.Version).ValueGeneratedNever();
            revision.Property(r => r.Name).HasMaxLength(Limits.ItemName);
            revision.HasIndex(r => new { r.WorkspaceId, r.At });
            revision.HasOne<Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId);
        });

        builder.Entity<Session>(session =>
        {
            session.ToTable("sessions");
            session.Property(s => s.DeviceName).HasMaxLength(Limits.Name);
            session.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId);
        });

        builder.Entity<RefreshToken>(token =>
        {
            token.ToTable("refresh_tokens");
            token.Property(t => t.TokenHash).HasMaxLength(64);
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasOne<Session>().WithMany().HasForeignKey(t => t.SessionId);
        });

        builder.Entity<AuditEvent>(audit =>
        {
            audit.ToTable("audit_events");
            audit.Property(a => a.Action).HasMaxLength(100);
            audit.HasIndex(a => new { a.WorkspaceId, a.Id });
            audit.HasIndex(a => new { a.UserId, a.Id });
        });

        builder.Entity<ApiMonitor>(monitor =>
        {
            monitor.ToTable("monitors");
            monitor.Property(m => m.Id).ValueGeneratedNever();
            monitor.Property(m => m.Name).HasMaxLength(Limits.Name);
            monitor.HasIndex(m => new { m.WorkspaceId, m.Name });
            monitor.HasIndex(m => m.NextRunAt).HasFilter("NOT paused");
            monitor.HasOne<Workspace>().WithMany().HasForeignKey(m => m.WorkspaceId);
        });

        builder.Entity<MonitorRun>(run =>
        {
            run.ToTable("monitor_runs");
            run.Property(r => r.Id).ValueGeneratedNever();
            run.HasIndex(r => new { r.MonitorId, r.Id });
            run.HasIndex(r => new { r.Status, r.QueuedAt });
            run.HasOne<ApiMonitor>().WithMany().HasForeignKey(r => r.MonitorId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AlertDelivery>(delivery =>
        {
            delivery.ToTable("alert_deliveries");
            delivery.Property(d => d.Id).ValueGeneratedNever();
            delivery.HasIndex(d => new { d.MonitorId, d.Id });
            delivery.HasIndex(d => d.NextAttemptAt).HasFilter("next_attempt_at IS NOT NULL");
            delivery.HasOne<ApiMonitor>().WithMany().HasForeignKey(d => d.MonitorId).OnDelete(DeleteBehavior.Cascade);
        });

        UseSnakeCase(builder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        configuration.Properties<WorkspaceRole>().HaveConversion<string>().HaveMaxLength(16);
        configuration.Properties<SyncKind>().HaveConversion<string>().HaveMaxLength(16);
        configuration.Properties<MonitorKind>().HaveConversion<string>().HaveMaxLength(16);
        configuration.Properties<MonitorState>().HaveConversion<string>().HaveMaxLength(16);
        configuration.Properties<RunStatus>().HaveConversion<string>().HaveMaxLength(16);
        configuration.Properties<RunTrigger>().HaveConversion<string>().HaveMaxLength(16);
        configuration.Properties<AlertKind>().HaveConversion<string>().HaveMaxLength(16);
    }

    /// <summary>Column names as PostgreSQL expects them, so hand-written SQL needs no quoting.</summary>
    private static void UseSnakeCase(ModelBuilder builder)
    {
        foreach (var property in builder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
        {
            property.SetColumnName(string.Concat(property.Name.Select((c, i) =>
                char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString())));
        }
    }
}
