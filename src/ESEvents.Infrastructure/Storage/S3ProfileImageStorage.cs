using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using ESEvents.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace ESEvents.Infrastructure.Storage;

public sealed class S3ProfileImageStorage(
    IAmazonS3 client,
    IOptions<ProfileImageStorageOptions> options) : IProfileImageStorage
{
    public async Task PutAsync(
        string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = options.Value.BucketName,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256
        }, cancellationToken);
    }

    public async Task<ProfileImageObject?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        try
        {
            using var response = await client.GetObjectAsync(options.Value.BucketName, key, cancellationToken);
            var content = new MemoryStream();
            await response.ResponseStream.CopyToAsync(content, cancellationToken);
            content.Position = 0;
            return new ProfileImageObject(content, response.Headers.ContentType);
        }
        catch (AmazonS3Exception exception) when (
            exception.StatusCode == HttpStatusCode.NotFound || exception.ErrorCode == "NoSuchKey")
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        await client.DeleteObjectAsync(options.Value.BucketName, key, cancellationToken);
    }

    private static void ValidateKey(string key)
    {
        if (!key.StartsWith("profile-images/", StringComparison.Ordinal))
            throw new ArgumentException("Profile image keys must use the profile-images prefix.", nameof(key));
    }
}
