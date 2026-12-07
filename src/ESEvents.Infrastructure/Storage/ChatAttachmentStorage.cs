using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using ESEvents.Application.Chat;

namespace ESEvents.Infrastructure.Storage;

public sealed class LocalChatAttachmentStorage(string root) : IChatAttachmentStorage
{
    private readonly string directory = Path.GetFullPath(root);

    private string ObjectPath(string key)
    {
        ValidateKey(key);
        return Path.Combine(directory, key.Replace('/', Path.DirectorySeparatorChar));
    }

    internal static void ValidateKey(string key)
    {
        var parts = key.Split('/');
        if (parts.Length != 3 || parts[0] != "chat-attachments" ||
            !Guid.TryParseExact(parts[1], "N", out _) || !Guid.TryParseExact(parts[2], "N", out _))
            throw new ArgumentException("Invalid attachment storage key.", nameof(key));
    }

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        var path = ObjectPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        await content.CopyToAsync(output, ct);
    }

    public Task<ChatAttachmentObject?> GetAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult<ChatAttachmentObject?>(new ChatAttachmentObject(
                new FileStream(ObjectPath(key), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true), "image/webp"));
        }
        catch (FileNotFoundException) { return Task.FromResult<ChatAttachmentObject?>(null); }
        catch (DirectoryNotFoundException) { return Task.FromResult<ChatAttachmentObject?>(null); }
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        File.Delete(ObjectPath(key));
        return Task.CompletedTask;
    }
}

public sealed class S3ChatAttachmentStorage(IAmazonS3 client, string bucket) : IChatAttachmentStorage, IDisposable
{
    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        LocalChatAttachmentStorage.ValidateKey(key);
        await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket, Key = key, InputStream = content, ContentType = contentType,
            ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256
        }, ct);
    }

    public async Task<ChatAttachmentObject?> GetAsync(string key, CancellationToken ct = default)
    {
        LocalChatAttachmentStorage.ValidateKey(key);
        try
        {
            using var response = await client.GetObjectAsync(bucket, key, ct);
            var buffer = new MemoryStream();
            try { await response.ResponseStream.CopyToAsync(buffer, ct); }
            catch { buffer.Dispose(); throw; }
            buffer.Position = 0;
            return new ChatAttachmentObject(buffer, response.Headers.ContentType);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound || exception.ErrorCode == "NoSuchKey")
        { return null; }
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        LocalChatAttachmentStorage.ValidateKey(key);
        await client.DeleteObjectAsync(bucket, key, ct);
    }

    public void Dispose() => client.Dispose();
}
