using System.Security.Cryptography;
using System.Text;

namespace ESEvents.Web.Services;

public sealed class CallIceServer
{
    public string[] Urls { get; set; } = [];
    public string? Username { get; set; }
    public string? Credential { get; set; }
}

public sealed class CallIceServers(IConfiguration configuration, TimeProvider clock)
{
    private static readonly TimeSpan CredentialLifetime = TimeSpan.FromHours(12);

    public async Task<CallIceServer[]> CreateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var servers = (configuration.GetSection("Calls:IceServers").Get<CallIceServer[]>() ?? []).ToList();
        var host = configuration["Calls:Turn:Host"];
        var secretFile = configuration["Calls:Turn:SecretFile"];
        if (string.IsNullOrWhiteSpace(host) && string.IsNullOrWhiteSpace(secretFile))
            return servers.ToArray();
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(secretFile) ||
            Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new InvalidOperationException("TURN requires a DNS name or IPv4 address and a secret file.");
        if (userId == Guid.Empty)
            throw new InvalidOperationException("TURN credentials require an authenticated user.");

        var secret = (await File.ReadAllTextAsync(secretFile, cancellationToken)).Trim();
        if (secret.Length != 64 || secret.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
            throw new InvalidOperationException("TURN secret must contain 64 lowercase hexadecimal characters.");

        var expires = clock.GetUtcNow().Add(CredentialLifetime).ToUnixTimeSeconds();
        var username = $"{expires}:{userId:D}";
        var digest = HMACSHA1.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(username));
        servers.Add(new CallIceServer
        {
            Urls = [$"turn:{host}:3478?transport=udp", $"turn:{host}:3478?transport=tcp"],
            Username = username,
            Credential = Convert.ToBase64String(digest)
        });
        return servers.ToArray();
    }
}
