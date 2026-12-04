using ESEvents.Application.Users;
using ESEvents.Domain.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ESEvents.Web.Controllers;

[ApiController]
[Authorize]
[Route("api/users")]
public sealed class UsersController(IUserService users) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> GetAll(CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        return Ok(await users.GetForCompanyAsync(requesterId, ct));
    }

    [HttpGet("directory")]
    public async Task<ActionResult<IReadOnlyList<CompanyUserDirectoryDto>>> GetDirectory(CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        return Ok(await users.GetCompanyDirectoryAsync(requesterId, ct));
    }

    [HttpPost]
    [AllowAnonymous]
    public async Task<ActionResult<UserDto>> Register(RegisterUserRequest request, CancellationToken ct)
    {
        var user = await users.RegisterAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = user.Id }, user);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<UserDto>> Get(Guid id, CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        var user = await users.GetAsync(id, requesterId, ct);
        return user is null ? NotFound() : user;
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<UserDto>> Update(Guid id, UpdateUserRequest request, CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        var user = await users.UpdateAsync(id, requesterId, request, ct);
        return user is null ? NotFound() : Ok(user);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (!TryGetUserId(out var requesterId)) return Unauthorized();
        var deleted = await users.DeleteAsync(id, requesterId, ct);
        return deleted ? NoContent() : NotFound();
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
}
