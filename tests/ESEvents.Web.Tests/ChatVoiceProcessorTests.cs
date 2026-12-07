using System.Diagnostics;
using System.Buffers.Binary;
using ESEvents.Web.Services;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ChatVoiceProcessorTests
{
    [Theory]
    [InlineData("webm", "audio/webm")]
    [InlineData("mp4", "audio/mp4")]
    public async Task ValidRecordingsAreNormalized(string format, string contentType)
    {
        var input = await RecordingAsync(format, 1);
        using var processor = new ChatVoiceProcessor();
        var output = await processor.ProcessAsync(input, contentType);
        Assert.InRange(output.Length, 1, ChatVoiceProcessor.MaxUploadBytes);
        Assert.Equal(0xff, output[0]);
        Assert.Equal(0xe0, output[1] & 0xe0);
    }

    [Fact]
    public async Task RejectsLongOrInvalidRecordings()
    {
        using var processor = new ChatVoiceProcessor();
        var longRecording = await RecordingAsync("webm", 61);
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(longRecording, "audio/webm"));
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync([1, 2, 3], "audio/webm"));
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync([1], "audio/wav"));
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(new byte[ChatVoiceProcessor.MaxUploadBytes + 1], "audio/webm"));
    }

    [Fact]
    public async Task AcceptsSixtySecondRecording()
    {
        using var processor = new ChatVoiceProcessor();
        var result = await processor.ProcessAsync(await RecordingAsync("webm", 60), "audio/webm");
        Assert.NotEmpty(result);
    }

    [Fact]
    public async Task AcceptsRecordingAtExactSizeLimit()
    {
        var source = await RecordingAsync("mp4", 1);
        var input = new byte[ChatVoiceProcessor.MaxUploadBytes];
        source.CopyTo(input, 0);
        var paddingSize = input.Length - source.Length;
        BinaryPrimitives.WriteUInt32BigEndian(input.AsSpan(source.Length, 4), (uint)paddingSize);
        "free"u8.CopyTo(input.AsSpan(source.Length + 4));
        using var processor = new ChatVoiceProcessor();
        Assert.NotEmpty(await processor.ProcessAsync(input, "audio/mp4"));
    }

    private static async Task<byte[]> RecordingAsync(string format, int seconds)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "ffmpeg", RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true
            }
        };
        var codec = format == "webm" ? "libopus" : "aac";
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", $"sine=frequency=440:duration={seconds}", "-c:a", codec };
        if (format == "mp4") args.AddRange(["-movflags", "frag_keyframe+empty_moov"]);
        args.AddRange(["-f", format, "pipe:1"]);
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var error = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
        return output.ToArray();
    }
}
