using ESEvents.Application.Departments;
using ESEvents.Application.Companies;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ESEvents.Web.Controllers;

[ApiController]
[Authorize]
[Route("api/departments")]
public sealed class DepartmentsController(IDepartmentService departments, ICompanyService companies) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<DepartmentDto>>> GetAll(CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var memberships = await companies.GetForUserAsync(userId, ct);
        if (memberships.Count != 1)
            return Forbid();
        return Ok(await departments.GetForCompanyAsync(memberships[0].Id, userId, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DepartmentDetailDto>> Get(Guid id, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var department = await departments.GetAsync(id, userId, ct);
        return department is null ? NotFound() : department;
    }

    [HttpPost]
    public async Task<ActionResult<DepartmentDetailDto>> Create(CreateDepartmentRequest request, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var department = await departments.CreateAsync(userId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = department.Id }, department);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<DepartmentDetailDto>> Update(Guid id, UpdateDepartmentRequest request, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var department = await departments.UpdateAsync(id, userId, request, ct);
        return department is null ? NotFound() : Ok(department);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        return await departments.DeleteAsync(id, userId, ct) ? NoContent() : NotFound();
    }

    [HttpPut("{id:guid}/members/{userId:guid}")]
    public async Task<ActionResult<DepartmentDetailDto>> AddMember(Guid id, Guid userId, CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        var department = await departments.AddMemberAsync(id, userId, requesterId, ct);
        return department is null ? NotFound() : Ok(department);
    }

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    public async Task<ActionResult<DepartmentDetailDto>> RemoveMember(Guid id, Guid userId, CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        var department = await departments.RemoveMemberAsync(id, userId, requesterId, ct);
        return department is null ? NotFound() : Ok(department);
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
}
