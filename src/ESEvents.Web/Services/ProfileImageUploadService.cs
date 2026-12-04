using System.IO;
using ESEvents.Application.Abstractions;
using ESEvents.Application.Users;
using Microsoft.AspNetCore.Components.Forms;

namespace ESEvents.Web.Services;

public sealed class ProfileImageUploadService(
    IUserService users,
    IProfileImageStorage storage,
    ProfileImageChangedNotifier notifier,
    ILogger<ProfileImageUploadService> logger)
{
    public const long MaxUploadBytes = 5 * 1024 * 1024;

    public async Task<ProfileImageUpdateResult> UploadAsync(
        Guid userId, IBrowserFile file, CancellationToken cancellationToken = default)
    {
        if (file.Size is <= 0 or > MaxUploadBytes)
            throw new InvalidDataException("Choose an image that is no larger than 5 MB.");

        await using var buffer = new MemoryStream((int)file.Size);
        await using (var input = file.OpenReadStream(MaxUploadBytes, cancellationToken))
            await input.CopyToAsync(buffer, cancellationToken);

        var image = buffer.ToArray();
        var (extension, contentType) = DetectImageType(image);
        var oldKey = await users.GetProfileImageKeyAsync(userId, userId, cancellationToken);
        var newKey = $"profile-images/{userId:D}/{Guid.NewGuid():N}.{extension}";
        await using var upload = new MemoryStream(image, writable: false);
        await storage.PutAsync(newKey, upload, contentType, cancellationToken);

        UserDto profile;
        try
        {
            profile = await users.UpdateProfileImageKeyAsync(userId, userId, newKey, cancellationToken)
                ?? throw new InvalidOperationException("The profile no longer exists.");
        }
        catch
        {
            try
            {
                await storage.DeleteAsync(newKey, CancellationToken.None);
            }
            catch (Exception cleanupException)
            {
                logger.LogError(cleanupException, "Could not clean up an unassigned profile image for user {UserId}", userId);
            }

            throw;
        }

        var cleanupFailed = await DeleteOldImageAsync(oldKey, userId, cancellationToken);
        notifier.Notify(userId);
        return new ProfileImageUpdateResult(profile, cleanupFailed);
    }

    public async Task<ProfileImageUpdateResult> RemoveAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var oldKey = await users.GetProfileImageKeyAsync(userId, userId, cancellationToken);
        var profile = await users.UpdateProfileImageKeyAsync(userId, userId, null, cancellationToken)
            ?? throw new InvalidOperationException("The profile no longer exists.");
        var cleanupFailed = await DeleteOldImageAsync(oldKey, userId, cancellationToken);
        notifier.Notify(userId);
        return new ProfileImageUpdateResult(profile, cleanupFailed);
    }

    private async Task<bool> DeleteOldImageAsync(string? key, Guid userId, CancellationToken cancellationToken)
    {
        if (key is null) return false;
        try
        {
            await storage.DeleteAsync(key, cancellationToken);
            return false;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not remove the previous profile image for user {UserId}", userId);
            return true;
        }
    }

    private static (string Extension, string ContentType) DetectImageType(byte[] image)
    {
        ReadOnlySpan<byte> bytes = image;
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return ("png", "image/png");
        if (bytes.Length >= 3 && bytes[..3].SequenceEqual(new byte[] { 255, 216, 255 }))
            return ("jpg", "image/jpeg");
        if (bytes.Length >= 12 &&
            bytes[..4].SequenceEqual("RIFF"u8) &&
            bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ("webp", "image/webp");

        throw new InvalidDataException("Use a JPEG, PNG, or WebP image.");
    }
}

public sealed record ProfileImageUpdateResult(UserDto Profile, bool PreviousImageCleanupFailed);
