using ESEvents.Application.Abstractions;
using ESEvents.Application.Users;
using ESEvents.Domain.Users;
using ESEvents.Web.Services;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ProfileImageUploadServiceTests
{
    [Fact]
    public async Task UploadAsync_RejectsUnsupportedImageBeforeStorageAccess()
    {
        var users = new Mock<IUserService>();
        var storage = new Mock<IProfileImageStorage>();
        var service = CreateService(users, storage);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.UploadAsync(Guid.NewGuid(), new TestBrowserFile([1, 2, 3, 4])));

        users.VerifyNoOtherCalls();
        storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UploadAsync_RejectsFilesOverLimitBeforeOpeningStream()
    {
        var users = new Mock<IUserService>();
        var storage = new Mock<IProfileImageStorage>();
        var file = new TestBrowserFile([137, 80, 78, 71, 13, 10, 26, 10], ProfileImageUploadService.MaxUploadBytes + 1);
        var service = CreateService(users, storage);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.UploadAsync(Guid.NewGuid(), file));

        Assert.False(file.StreamWasOpened);
        users.VerifyNoOtherCalls();
        storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UploadAsync_StoresValidatedImageAndAssignsItsKey()
    {
        var userId = Guid.NewGuid();
        var users = new Mock<IUserService>();
        var storage = new Mock<IProfileImageStorage>();
        var profile = new UserDto(userId, "user@example.com", "First", "Last", null, null, SystemRole.User, UserStatus.Active);
        users.Setup(service => service.GetProfileImageKeyAsync(userId, userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        users.Setup(service => service.UpdateProfileImageKeyAsync(
                userId, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(profile);
        storage.Setup(service => service.PutAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = CreateService(users, storage);
        var file = new TestBrowserFile([137, 80, 78, 71, 13, 10, 26, 10]);

        var result = await service.UploadAsync(userId, file);

        Assert.Same(profile, result.Profile);
        storage.Verify(storageService => storageService.PutAsync(
            It.Is<string>(key => key.StartsWith($"profile-images/{userId:D}/", StringComparison.Ordinal) && key.EndsWith(".png", StringComparison.Ordinal)),
            It.IsAny<Stream>(),
            "image/png",
            It.IsAny<CancellationToken>()), Times.Once);
        users.Verify(userService => userService.UpdateProfileImageKeyAsync(
            userId, userId, It.Is<string>(key => key.StartsWith($"profile-images/{userId:D}/", StringComparison.Ordinal)), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static ProfileImageUploadService CreateService(
        Mock<IUserService> users,
        Mock<IProfileImageStorage> storage) =>
        new(users.Object, storage.Object, new ProfileImageChangedNotifier(),
            NullLogger<ProfileImageUploadService>.Instance);

    private sealed class TestBrowserFile(byte[] content, long? declaredSize = null) : IBrowserFile
    {
        public string Name => "profile.png";
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public long Size => declaredSize ?? content.Length;
        public string ContentType => "image/png";
        public bool StreamWasOpened { get; private set; }

        public Stream OpenReadStream(long maxAllowedSize, CancellationToken cancellationToken = default)
        {
            StreamWasOpened = true;
            cancellationToken.ThrowIfCancellationRequested();
            if (Size > maxAllowedSize)
                throw new IOException("File exceeds the stream limit.");
            return new MemoryStream(content, writable: false);
        }
    }
}
