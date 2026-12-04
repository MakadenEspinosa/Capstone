using System.Collections.Concurrent;
using ESEvents.Application.Abstractions;

namespace ESEvents.Infrastructure.Storage;

public sealed class InMemoryProfileImageStorage : IProfileImageStorage
{
    private sealed record StoredImage(byte[] Content, string ContentType);

    private readonly ConcurrentDictionary<string, StoredImage> images = new(StringComparer.Ordinal);

    public async Task PutAsync(
        string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        images[key] = new StoredImage(buffer.ToArray(), contentType);
    }

    public Task<ProfileImageObject?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(key);
        return Task.FromResult(images.TryGetValue(key, out var image)
            ? new ProfileImageObject(new MemoryStream(image.Content, writable: false), image.ContentType)
            : null);
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(key);
        images.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    private static void ValidateKey(string key)
    {
        if (!key.StartsWith("profile-images/", StringComparison.Ordinal))
            throw new ArgumentException("Profile image keys must use the profile-images prefix.", nameof(key));
    }
}
