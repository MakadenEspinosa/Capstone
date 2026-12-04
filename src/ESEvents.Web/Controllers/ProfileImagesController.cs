using System.Security.Claims;
using ESEvents.Application.Abstractions;
using ESEvents.Application.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ESEvents.Web.Controllers;

[ApiController]
[Authorize]
[Route("api/users/{id:guid}/profile-image")]
public sealed class ProfileImagesController(
    IUserService users,
    IProfileImageStorage storage) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var requesterId))
            return Unauthorized();

        var key = await users.GetProfileImageKeyAsync(id, requesterId, cancellationToken);
        if (key is null) return NotFound();

        var image = await storage.GetAsync(key, cancellationToken);
        if (image is null) return NotFound();

        Response.Headers.CacheControl = "private, max-age=300";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image.Content, image.ContentType);
    }
}
