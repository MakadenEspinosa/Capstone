using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using ESEvents.Web.Services;
using Microsoft.AspNetCore.Components.Forms;
using Moq;
using SkiaSharp;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ChatAttachmentTests
{
    [Fact]
    public async Task ExactFiveMiBLimitIsAcceptedAndOriginalBytesAreNotRetained()
    {
        using var processor = new ChatImageProcessor();
        using var bitmap = new SKBitmap(1, 1);
        bitmap.Erase(SKColors.Transparent);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 80);
        var bytes = new byte[ChatImageProcessor.MaxUploadBytes];
        encoded.ToArray().CopyTo(bytes, 0);
        var result = await processor.ProcessAsync(new BrowserFile(bytes, "limit.png"), null, default);
        Assert.True(result.Length < bytes.Length);
        using var decoded = SKCodec.Create(new MemoryStream(result));
        Assert.Equal(SKEncodedImageFormat.Webp, decoded.EncodedFormat);
        using var pixels = SKBitmap.Decode(result);
        Assert.Equal(0, pixels.GetPixel(0, 0).Alpha);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, "photo.jpeg")]
    [InlineData(SKEncodedImageFormat.Png, "photo.png")]
    [InlineData(SKEncodedImageFormat.Webp, "photo.webp")]
    public async Task ImagesAreDecodedResizedAndReencoded(SKEncodedImageFormat format, string name)
    {
        using var processor = new ChatImageProcessor();
        using var bitmap = new SKBitmap(1800, 900);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 80);
        var bytes = await processor.ProcessAsync(new BrowserFile(encoded.ToArray(), name), null, default);
        using var output = SKCodec.Create(new MemoryStream(bytes));
        Assert.Equal(SKEncodedImageFormat.Webp, output.EncodedFormat);
        Assert.Equal(1600, output.Info.Width);
        Assert.Equal(800, output.Info.Height);
        Assert.InRange(bytes.Length, 1, (int)ChatImageProcessor.MaxUploadBytes);
    }

    [Theory]
    [InlineData("photo.png", 0)]
    [InlineData("disk.img", 100)]
    [InlineData("drawing.svg", 100)]
    [InlineData("photo.jpg", 5242881)]
    public async Task InvalidExtensionsAndSizesAreRejectedBeforeReading(string name, long size)
    {
        using var processor = new ChatImageProcessor();
        var file = new BrowserFile([1, 2, 3], name, size);
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(file, null, default));
        Assert.False(file.Opened);
    }

    [Fact]
    public async Task SpoofedAndTruncatedImagesAreRejected()
    {
        using var processor = new ChatImageProcessor();
        foreach (var bytes in new byte[][] { "<svg/>"u8.ToArray(), [137, 80, 78, 71, 13, 10, 26, 10] })
            await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(new BrowserFile(bytes, "photo.png"), null, default));
        using var bitmap = new SKBitmap(4097, 1);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 80);
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(new BrowserFile(encoded.ToArray(), "wide.png"), null, default));
    }

    [Fact]
    public async Task InterruptedObjectWriteKeepsCleanupRecordAndRetriesSameUpload()
    {
        var access = new Mock<IChatAttachmentService>();
        var repository = new Mock<IChatAttachmentRepository>();
        var storage = new Mock<IChatAttachmentStorage>();
        var work = new Mock<IUnitOfWork>();
        ChatAttachment? row = null;
        repository.Setup(repo => repo.GetForUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => row);
        repository.Setup(repo => repo.AddAsync(It.IsAny<ChatAttachment>(), It.IsAny<CancellationToken>()))
            .Callback((ChatAttachment item, CancellationToken _) => row = item).Returns(Task.CompletedTask);
        work.Setup(unit => unit.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> action, CancellationToken ct) => action(ct));
        storage.SetupSequence(store => store.PutAsync(It.IsAny<string>(), It.IsAny<Stream>(), "image/webp", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Interrupted")).Returns(Task.CompletedTask);
        using var processor = new ChatImageProcessor();
        var service = new ChatImageUploadService(access.Object, repository.Object, storage.Object, work.Object, processor);
        var id = Guid.NewGuid();
        var company = Guid.NewGuid();
        var sender = Guid.NewGuid();
        var receiver = Guid.NewGuid();
        using var bitmap = new SKBitmap(2, 2);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 80);
        var file = new BrowserFile(encoded.ToArray(), "image.png");
        await Assert.ThrowsAsync<IOException>(() => service.UploadAsync(id, company, sender, receiver, null, file));
        Assert.NotNull(row);
        Assert.False(row.IsUploaded);
        Assert.Null(row.MessageTimestamp);
        Assert.Equal(id, await service.UploadAsync(id, company, sender, receiver, null, file));
        Assert.True(row.IsUploaded);
        repository.Verify(repo => repo.AddAsync(It.IsAny<ChatAttachment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DownloadsRequireCurrentMembershipAndSavedMessage()
    {
        var company = Guid.NewGuid();
        var sender = Guid.NewGuid();
        var receiver = Guid.NewGuid();
        var group = Guid.NewGuid();
        var repository = new Mock<IChatAttachmentRepository>();
        var storage = new Mock<IChatAttachmentStorage>();
        var companies = new Mock<ICompanyService>();
        var groups = new Mock<IGroupMessageService>();
        var messages = new Mock<IChatRepository>();
        var groupMessages = new Mock<IGroupMessageRepository>();
        foreach (var user in new[] { sender, receiver })
        {
            companies.Setup(service => service.GetCompanyIdsForUserAsync(user, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { company });
            companies.Setup(service => service.IsMemberAsync(company, user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }

        var row = ChatAttachment.Create(Guid.NewGuid(), company, sender, receiver, null, "image/webp", 10);
        repository.Setup(repo => repo.GetAsync(row.Id, It.IsAny<CancellationToken>())).ReturnsAsync(row);
        var service = new ChatAttachmentService(repository.Object, storage.Object, companies.Object, groups.Object, messages.Object, groupMessages.Object);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.DownloadAsync(row.Id, receiver));
        row.CompleteUpload();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        row.Bind(company, sender, receiver, null, timestamp);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DownloadAsync(row.Id, Guid.NewGuid()));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.DownloadAsync(row.Id, receiver));
        var message = ChatMessage.CreateFromDatabase(row.Id, company, sender, receiver, "Shared image",
            timestamp, false, null, false, DateTime.UtcNow);
        messages.Setup(repo => repo.GetMessageAsync(company, sender, receiver, timestamp, row.Id, It.IsAny<CancellationToken>())).ReturnsAsync(message);
        storage.Setup(store => store.GetAsync(row.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatAttachmentObject(new MemoryStream([1]), "image/webp"));
        await using var content = (await service.DownloadAsync(row.Id, receiver)).Content;
        message.Delete();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.DownloadAsync(row.Id, receiver));
        companies.Setup(service => service.IsMemberAsync(company, receiver, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DownloadAsync(row.Id, receiver));

        var groupRow = ChatAttachment.Create(Guid.NewGuid(), company, sender, null, group, "image/webp", 10);
        groupRow.CompleteUpload();
        groupRow.Bind(company, sender, null, group, timestamp);
        repository.Setup(repo => repo.GetAsync(groupRow.Id, It.IsAny<CancellationToken>())).ReturnsAsync(groupRow);
        companies.Setup(service => service.IsMemberAsync(company, receiver, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        groups.Setup(service => service.GetHistoryAsync(company, group, receiver, 1, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("Removed"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DownloadAsync(groupRow.Id, receiver));
        storage.Verify(store => store.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DownloadUsesRecordedVoiceContentTypeRatherThanLocalStorageDefault()
    {
        var company = Guid.NewGuid();
        var sender = Guid.NewGuid();
        var receiver = Guid.NewGuid();
        var row = ChatAttachment.Create(Guid.NewGuid(), company, sender, receiver, null, "audio/mpeg", 10);
        row.CompleteUpload();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        row.Bind(company, sender, receiver, null, timestamp);
        var repository = new Mock<IChatAttachmentRepository>();
        repository.Setup(repo => repo.GetAsync(row.Id, It.IsAny<CancellationToken>())).ReturnsAsync(row);
        var storage = new Mock<IChatAttachmentStorage>();
        storage.Setup(store => store.GetAsync(row.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatAttachmentObject(new MemoryStream([1]), "image/webp"));
        var companies = new Mock<ICompanyService>();
        foreach (var user in new[] { sender, receiver })
        {
            companies.Setup(service => service.GetCompanyIdsForUserAsync(user, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { company });
            companies.Setup(service => service.IsMemberAsync(company, user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }
        var messages = new Mock<IChatRepository>();
        messages.Setup(repo => repo.GetMessageAsync(company, sender, receiver, timestamp, row.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ChatMessage.CreateVoice(company, sender, receiver, row.Id, timestamp));
        var service = new ChatAttachmentService(repository.Object, storage.Object, companies.Object,
            Mock.Of<IGroupMessageService>(), messages.Object, Mock.Of<IGroupMessageRepository>());
        var result = await service.DownloadAsync(row.Id, receiver);
        await using var content = result.Content;
        Assert.Equal("audio/mpeg", result.ContentType);
    }

    private sealed class BrowserFile(byte[] bytes, string name, long? size = null) : IBrowserFile
    {
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => size ?? bytes.Length;
        public string ContentType => "application/octet-stream";
        public bool Opened { get; private set; }
        public Stream OpenReadStream(long maxAllowedSize, CancellationToken cancellationToken = default)
        {
            Opened = true;
            cancellationToken.ThrowIfCancellationRequested();
            return new MemoryStream(bytes, false);
        }
    }
}
