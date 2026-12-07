using System.Security.Claims;
using ESEvents.Application.Chat;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ESEvents.Web.Controllers;

[ApiController]
[Authorize]
[Route("api/chat/attachments")]
public sealed class ChatAttachmentsController(IChatAttachmentService attachments) : ControllerBase
{
    /// <summary>Reads an unexpired attachment from a currently accessible conversation.</summary>
    [HttpGet("{id:guid}")]
    [Produces("image/webp", "audio/mpeg")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var attachment = await attachments.DownloadAsync(id, userId, cancellationToken);
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        var filename = attachment.ContentType == "audio/mpeg" ? $"chat-voice-{id:N}.mp3" : $"chat-image-{id:N}.webp";
        return File(attachment.Content, attachment.ContentType, filename);
    }
}
