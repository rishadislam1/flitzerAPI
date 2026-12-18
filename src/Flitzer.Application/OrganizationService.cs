using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>Organizations belong to one person. Sharing happens through workspaces only.</summary>
public class OrganizationService(IAppDb db, Audit audit, TimeProvider clock)
{
    public Task<List<OrganizationResponse>> ListAsync(Guid userId, CancellationToken ct) =>
        db.Organizations
            .Where(o => o.OwnerId == userId)
            .OrderBy(o => o.Name)
            .Select(o => new OrganizationResponse(o.Id, o.Name, o.CreatedAt))
            .ToListAsync(ct);

    public async Task<OrganizationResponse> GetAsync(Guid userId, Guid id, CancellationToken ct) =>
        Response(await OwnedAsync(userId, id, ct));

    public async Task<OrganizationResponse> CreateAsync(Guid userId, OrganizationRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var organization = new Organization
        {
            OwnerId = userId,
            Name = Text.Required(request.Name, "name"),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Organizations.Add(organization);
        audit.Add("organization.created", userId, subjectId: organization.Id);
        await db.SaveChangesAsync(ct);
        return Response(organization);
    }

    public async Task<OrganizationResponse> RenameAsync(Guid userId, Guid id, OrganizationRequest request, CancellationToken ct)
    {
        var organization = await OwnedAsync(userId, id, ct);
        organization.Name = Text.Required(request.Name, "name");
        organization.UpdatedAt = clock.GetUtcNow();
        audit.Add("organization.renamed", userId, subjectId: id);
        await db.SaveChangesAsync(ct);
        return Response(organization);
    }

    public async Task DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var organization = await OwnedAsync(userId, id, ct);
        if (await db.Workspaces.AnyAsync(w => w.OrganizationId == id && w.DeletedAt == null, ct))
        {
            throw new ConflictException("organization_not_empty", "Delete the organization's workspaces first.");
        }

        db.Organizations.Remove(organization);
        audit.Add("organization.deleted", userId, subjectId: id);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Organization> OwnedAsync(Guid userId, Guid id, CancellationToken ct) =>
        await db.Organizations.SingleOrDefaultAsync(o => o.Id == id && o.OwnerId == userId, ct)
        ?? throw new NotFoundException();

    private static OrganizationResponse Response(Organization o) => new(o.Id, o.Name, o.CreatedAt);
}
