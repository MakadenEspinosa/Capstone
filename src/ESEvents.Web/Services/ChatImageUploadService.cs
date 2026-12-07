using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;
using ESEvents.Domain.Chat;
using Microsoft.AspNetCore.Components.Forms;
using SkiaSharp;

namespace ESEvents.Web.Services;

public interface IChatImageUploadService
{
    Task<Guid> UploadAsync(Guid id, Guid companyId, Guid userId, Guid? receiverId, Guid? groupId,
        IBrowserFile file, Func<int, Task>? progress = null, CancellationToken ct = default);
}

public sealed class ChatImageProcessor : IDisposable
{
    public const long MaxUploadBytes = 5 * 1024 * 1024;
    private readonly SemaphoreSlim processing = new(2);

    public async Task<byte[]> ProcessAsync(IBrowserFile file, Func<int, Task>? progress, CancellationToken ct)
    {
        if (file.Size is <= 0 or > MaxUploadBytes)
            throw new InvalidDataException("Choose a JPG, JPEG, PNG, or WebP image no larger than 5 MB.");
        if (Path.GetExtension(file.Name).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            throw new InvalidDataException("Only JPG, JPEG, PNG, and WebP images are supported.");
        await processing.WaitAsync(ct);
        try
        {
            await using var buffer = new MemoryStream();
            await using (var input = file.OpenReadStream(MaxUploadBytes, ct))
            {
                var chunk = new byte[81920];
                int count;
                while ((count = await input.ReadAsync(chunk, ct)) > 0)
                {
                    if (buffer.Length + count > MaxUploadBytes) throw new InvalidDataException("Image exceeds 5 MB.");
                    await buffer.WriteAsync(chunk.AsMemory(0, count), ct);
                    if (progress is not null) await progress((int)Math.Min(90, buffer.Length * 90 / file.Size));
                }
            }
            buffer.Position = 0;
            using var codec = SKCodec.Create(buffer);
            if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
                throw new InvalidDataException("The file contents must be a JPEG, PNG, or WebP image.");
            var info = codec.Info;
            if (info.Width > 4096 || info.Height > 4096 || (long)info.Width * info.Height > 16_000_000)
                throw new InvalidDataException("Image dimensions must be at most 4096 pixels per side and 16 megapixels.");
            if (codec.FrameCount > 1)
                throw new InvalidDataException("Animated images are not supported.");
            using var bitmap = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("The image is damaged or invalid.");
            var swapped = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            var width = swapped ? info.Height : info.Width;
            var height = swapped ? info.Width : info.Height;
            var scale = Math.Min(1d, 1600d / Math.Max(width, height));
            using var resized = new SKBitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)), false);
            using (var canvas = new SKCanvas(resized))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Scale((float)resized.Width / width, (float)resized.Height / height);
                Orient(canvas, codec.EncodedOrigin, info.Width, info.Height);
                using var decoded = SKImage.FromBitmap(bitmap);
                canvas.DrawImage(decoded, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            }
            ct.ThrowIfCancellationRequested();
            using var image = SKImage.FromBitmap(resized);
            using var output = image.Encode(SKEncodedImageFormat.Webp, 80)
                ?? throw new InvalidDataException("The image could not be encoded.");
            if (output.Size is <= 0 or > MaxUploadBytes)
                throw new InvalidDataException("Processed image exceeds the 5 MB limit.");
            return output.ToArray();
        }
        finally { processing.Release(); }
    }

    private static void Orient(SKCanvas canvas, SKEncodedOrigin origin, int width, int height)
    {
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Translate(width, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(width, height); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Translate(0, height); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(height, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(height, width); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, width); canvas.RotateDegrees(270); break;
        }
    }

    public void Dispose() => processing.Dispose();
}

public sealed class ChatImageUploadService(IChatAttachmentService access, IChatAttachmentRepository attachments,
    IChatAttachmentStorage storage, IUnitOfWork work, ChatImageProcessor processor) : IChatImageUploadService
{
    public async Task<Guid> UploadAsync(Guid id, Guid companyId, Guid userId, Guid? receiverId, Guid? groupId,
        IBrowserFile file, Func<int, Task>? progress = null, CancellationToken ct = default)
    {
        await access.EnsureTargetAsync(companyId, userId, receiverId, groupId, ct);
        var bytes = await processor.ProcessAsync(file, progress, ct);
        await ChatAttachmentWriter.WriteAsync(attachments, storage, work, id, companyId, userId,
            receiverId, groupId, "image/webp", bytes, ct);
        if (progress is not null) await progress(100);
        return id;
    }
}

internal static class ChatAttachmentWriter
{
    public static async Task WriteAsync(IChatAttachmentRepository attachments, IChatAttachmentStorage storage,
        IUnitOfWork work, Guid id, Guid companyId, Guid userId, Guid? receiverId, Guid? groupId,
        string contentType, byte[] bytes, CancellationToken ct)
    {
        // Commit the cleanup record before writing bytes, so interrupted uploads never become untracked objects.
        await work.ExecuteInTransactionAsync(async token =>
        {
            var existing = await attachments.GetForUpdateAsync(id, token);
            if (existing is null)
                await attachments.AddAsync(ChatAttachment.Create(id, companyId, userId, receiverId, groupId, contentType, bytes.Length), token);
            else ValidateExisting(existing, companyId, userId, receiverId, groupId, contentType);
            await work.SaveChangesAsync(token);
        }, ct);
        await work.ExecuteInTransactionAsync(async token =>
        {
            var attachment = await attachments.GetForUpdateAsync(id, token)
                ?? throw new KeyNotFoundException("The upload expired. Create the attachment again.");
            ValidateExisting(attachment, companyId, userId, receiverId, groupId, contentType);
            if (attachment.IsUploaded) return;
            await using var content = new MemoryStream(bytes, false);
            await storage.PutAsync(attachment.StorageKey, content, attachment.ContentType, token);
            attachment.CompleteUpload();
            await work.SaveChangesAsync(token);
        }, ct);
    }

    private static void ValidateExisting(ChatAttachment attachment, Guid companyId, Guid userId, Guid? receiverId, Guid? groupId, string contentType)
    {
        if (attachment.CompanyId != companyId || attachment.UploaderId != userId ||
            attachment.ReceiverId != receiverId || attachment.GroupId != groupId)
            throw new UnauthorizedAccessException("This upload belongs to a different conversation.");
        if (attachment.ContentType != contentType)
            throw new InvalidDataException("This upload ID belongs to a different attachment type.");
        if (attachment.ExpiresAtUtc <= DateTime.UtcNow)
            throw new InvalidDataException("The upload expired. Create the attachment again.");
    }
}
