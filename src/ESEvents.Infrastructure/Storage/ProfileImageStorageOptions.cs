namespace ESEvents.Infrastructure.Storage;

public sealed class ProfileImageStorageOptions
{
    public string Provider { get; set; } = "InMemory";
    public string? BucketName { get; set; }
    public string? Region { get; set; }
}
