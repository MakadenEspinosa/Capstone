using ESEvents.Web.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class CallIceServersTests
{
    [Fact]
    public async Task ConfiguredTurnIssuesCoturnCompatibleTimeLimitedCredentialsPerCall()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, new string('a', 64));
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Calls:Turn:Host"] = "turn.example.test",
                ["Calls:Turn:SecretFile"] = path
            }).Build();
            var clock = new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1700000000));
            var factory = new CallIceServers(configuration, clock);

            var server = Assert.Single(await factory.CreateAsync(Guid.Parse("11111111-1111-1111-1111-111111111111")));

            Assert.Equal("1700043200:11111111-1111-1111-1111-111111111111", server.Username);
            Assert.Equal("t5fD8gGooNUgYXPBcX50QmU9L38=", server.Credential);
            Assert.Equal(["turn:turn.example.test:3478?transport=udp", "turn:turn.example.test:3478?transport=tcp"], server.Urls);
            clock.Now = clock.Now.AddHours(1);
            var later = Assert.Single(await factory.CreateAsync(Guid.Parse("11111111-1111-1111-1111-111111111111")));
            Assert.NotEqual(server.Username, later.Username);
            Assert.NotEqual(server.Credential, later.Credential);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task UnconfiguredTurnPreservesExistingIceServers()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Calls:IceServers:0:Urls:0"] = "stun:example.test:3478"
        }).Build();

        var server = Assert.Single(await new CallIceServers(configuration, TimeProvider.System).CreateAsync(Guid.NewGuid()));

        Assert.Equal("stun:example.test:3478", Assert.Single(server.Urls));
        Assert.Null(server.Credential);
    }

    [Fact]
    public async Task IncompleteOrInvalidTurnConfigurationFailsExplicitly()
    {
        var incomplete = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Calls:Turn:Host"] = "turn.example.test"
        }).Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CallIceServers(incomplete, TimeProvider.System).CreateAsync(Guid.NewGuid()));

        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "invalid secret");
            var invalid = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Calls:Turn:Host"] = "turn.example.test",
                ["Calls:Turn:SecretFile"] = path
            }).Build();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new CallIceServers(invalid, TimeProvider.System).CreateAsync(Guid.NewGuid()));
        }
        finally { File.Delete(path); }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
