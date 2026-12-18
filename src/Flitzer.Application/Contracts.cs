/*
 * What goes over the wire. These types and the controllers are the API contract:
 * docs/openapi.v1.json is generated from them and a test keeps the two equal.
 */
using System.ComponentModel.DataAnnotations;
using Flitzer.Domain;

namespace Flitzer.Application;

public static class Limits
{
    public const int Name = 100;
    public const int Description = 2000;
    public const int Email = 254;
    public const int Password = 128;
    public const int Token = 200;
    public const int ItemName = 200;
    public const int ItemContent = 1_000_000;
    public const int Changes = 100;
}

public record RegisterRequest(
    [Required, EmailAddress, StringLength(Limits.Email)] string Email,
    [Required, StringLength(Limits.Password, MinimumLength = 12)] string Password,
    [Required, StringLength(Limits.Name)] string DisplayName);

public record LoginRequest(
    [Required, StringLength(Limits.Email)] string Email,
    [Required, StringLength(Limits.Password)] string Password,
    [StringLength(Limits.Name)] string? DeviceName = null);

public record RefreshRequest([Required, StringLength(Limits.Token)] string RefreshToken);

public record TokenResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public record ProfileResponse(Guid Id, string Email, string DisplayName, DateTimeOffset CreatedAt);

public record UpdateProfileRequest([Required, StringLength(Limits.Name)] string DisplayName);

public record ChangePasswordRequest(
    [Required, StringLength(Limits.Password)] string CurrentPassword,
    [Required, StringLength(Limits.Password, MinimumLength = 12)] string NewPassword);

public record SessionResponse(
    Guid Id,
    string DeviceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUsedAt,
    bool Current);

public record OrganizationRequest([Required, StringLength(Limits.Name)] string Name);

public record OrganizationResponse(Guid Id, string Name, DateTimeOffset CreatedAt);

public record CreateWorkspaceRequest(
    [Required, StringLength(Limits.Name)] string Name,
    [StringLength(Limits.Description)] string? Description = null,
    Guid? OrganizationId = null);

public record WorkspaceSettingsRequest(
    [Required, StringLength(Limits.Name)] string Name,
    [Required(AllowEmptyStrings = true), StringLength(Limits.Description)] string Description,
    [Required] bool? EditorsManageEnvironments,
    [Required, Range(1, 30)] int? InvitationDays);

public record WorkspaceResponse(
    Guid Id,
    Guid? OrganizationId,
    string Name,
    string Description,
    bool EditorsManageEnvironments,
    int InvitationDays,
    WorkspaceRole Role,
    IReadOnlyList<Permission> Permissions,
    int SeatsUsed,
    int SeatLimit,
    DateTimeOffset CreatedAt);

public record MemberResponse(Guid UserId, string Email, string DisplayName, WorkspaceRole Role, DateTimeOffset JoinedAt);

public record ChangeRoleRequest([Required] WorkspaceRole? Role);

public record TransferOwnershipRequest([Required] Guid? UserId);

public record InviteRequest(
    [Required, EmailAddress, StringLength(Limits.Email)] string Email,
    [Required] WorkspaceRole? Role);

public record InvitationResponse(Guid Id, string Email, WorkspaceRole Role, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// The token appears here once, and only the invited address can use it. When EmailSent is false
/// the inviter passes it on.
/// </summary>
public record CreatedInvitationResponse(InvitationResponse Invitation, string Token, bool EmailSent);

public record AcceptInvitationRequest([Required, StringLength(Limits.Token)] string Token);

public record CreateSharedItemRequest(
    [Required, StringLength(Limits.Name)] string Name,
    [StringLength(Limits.Description)] string? Description = null);

public record UpdateSharedItemRequest(
    [Required, StringLength(Limits.Name)] string Name,
    [Required(AllowEmptyStrings = true), StringLength(Limits.Description)] string Description,
    [Required] int? Version);

public record SharedItemResponse(
    Guid Id,
    string Name,
    string Description,
    int Version,
    Guid UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public record AuditEventResponse(Guid Id, string Action, Guid? UserId, Guid? SubjectId, DateTimeOffset At);

public record SyncItemResponse(
    Guid Id,
    SyncKind Kind,
    Guid? ParentId,
    string Name,
    int Position,
    string Content,
    int Version,
    bool Deleted,
    Guid UpdatedBy,
    DateTimeOffset UpdatedAt);

/// <summary>Everything changed after "since". Ask again from the cursor while there is more.</summary>
public record PullResponse(long Cursor, bool HasMore, IReadOnlyList<SyncItemResponse> Items);

/// <summary>One item as the device has it now. BaseVersion is the version it started from, 0 if new.</summary>
public record ItemChange(
    [Required] Guid? Id,
    [Required] SyncKind? Kind,
    [Required] int? BaseVersion,
    Guid? ParentId,
    [Required, StringLength(Limits.ItemName)] string Name,
    [Required, Range(0, 100_000)] int? Position,
    [Required, StringLength(Limits.ItemContent)] string Content,
    bool Deleted = false);

public record PushRequest([Required, MaxLength(Limits.Changes)] IReadOnlyList<ItemChange> Changes);

public enum ChangeStatus
{
    Applied,
    Conflict,
    Rejected,
}

/// <summary>Current is the server's item after an applied change, or the one in the way of a conflict.</summary>
public record ChangeResult(Guid Id, ChangeStatus Status, string? Code, SyncItemResponse? Current);

public record PushResponse(IReadOnlyList<ChangeResult> Results);

public record VersionResponse(
    int Version,
    string Name,
    Guid? ParentId,
    string Content,
    bool Deleted,
    Guid ChangedBy,
    string ChangedByName,
    DateTimeOffset At);

public record ActivityResponse(
    DateTimeOffset At,
    string Action,
    Guid? UserId,
    string UserName,
    Guid? ItemId,
    string? ItemName);
