namespace Flitzer.Domain;

public enum WorkspaceRole
{
    Viewer,
    Editor,
    Owner,
}

/// <summary>Everything a member can be allowed to do in a workspace.</summary>
public enum Permission
{
    ViewWorkspace,
    ManageCollections,
    ManageEnvironments,
    ManageMembers,
    ManageWorkspace,
    ViewAudit,
    ManageMonitors,
}

/// <summary>The one place that says which role may do what.</summary>
public static class Permissions
{
    public static IReadOnlyList<Permission> For(WorkspaceRole role, bool editorsManageEnvironments) =>
        role switch
        {
            WorkspaceRole.Owner => Enum.GetValues<Permission>(),
            WorkspaceRole.Editor when editorsManageEnvironments =>
                [
                    Permission.ViewWorkspace, Permission.ManageCollections, Permission.ManageEnvironments,
                    Permission.ManageMonitors,
                ],
            WorkspaceRole.Editor =>
                [Permission.ViewWorkspace, Permission.ManageCollections, Permission.ManageMonitors],
            _ => [Permission.ViewWorkspace],
        };
}
