using Flitzer.Application;
using Microsoft.AspNetCore.Mvc;

namespace Flitzer.Api.Controllers;

[Route("api/v1/organizations")]
public class OrganizationsController(OrganizationService organizations) : ApiController
{
    [HttpGet]
    public Task<List<OrganizationResponse>> List(CancellationToken ct) => organizations.ListAsync(UserId, ct);

    [HttpGet("{id:guid}")]
    public Task<OrganizationResponse> Get(Guid id, CancellationToken ct) => organizations.GetAsync(UserId, id, ct);

    [HttpPost]
    [ProducesResponseType<OrganizationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(OrganizationRequest request, CancellationToken ct)
    {
        var created = await organizations.CreateAsync(UserId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    public Task<OrganizationResponse> Rename(Guid id, OrganizationRequest request, CancellationToken ct) =>
        organizations.RenameAsync(UserId, id, request, ct);

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await organizations.DeleteAsync(UserId, id, ct);
        return NoContent();
    }
}
