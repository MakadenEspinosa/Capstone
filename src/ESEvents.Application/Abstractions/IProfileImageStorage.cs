namespace ESEvents.Application.Abstractions;

public interface IProfileImageStorage
{
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default);
    Task<ProfileImageObject?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

public sealed record ProfileImageObject(Stream Content, string ContentType);
