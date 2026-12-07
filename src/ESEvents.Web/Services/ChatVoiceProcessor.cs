using System.Diagnostics;

namespace ESEvents.Web.Services;

public sealed class ChatVoiceProcessor : IDisposable
{
    public const int MaxUploadBytes = 2 * 1024 * 1024;
    private const int BytesPerSecond = 16000 * 2;
    private readonly SemaphoreSlim processing = new(2);

    public async Task<byte[]> ProcessAsync(byte[] input, string contentType, CancellationToken ct = default)
    {
        await using var stream = new MemoryStream(input, false);
        return await ProcessAsync(stream, contentType, ct);
    }

    public async Task<byte[]> ProcessAsync(Stream input, string contentType, CancellationToken ct = default)
    {
        var format = contentType.Split(';', 2)[0].Trim().ToLowerInvariant() switch
        {
            "audio/webm" => "matroska",
            "audio/mp4" => "mov",
            _ => throw new InvalidDataException("This recording format is not supported.")
        };

        await processing.WaitAsync(ct);
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int count;
            while ((count = await input.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + count > MaxUploadBytes)
                    throw new InvalidDataException("A voice clip must be no larger than 2 MB.");
                await buffer.WriteAsync(chunk.AsMemory(0, count), ct);
            }
            if (buffer.Length == 0) throw new InvalidDataException("The voice clip is empty.");
            var pcm = await RunAsync(buffer.ToArray(), BytesPerSecond * 61,
                ["-f", format, "-i", "pipe:0", "-map", "0:a:0", "-vn", "-sn", "-dn",
                 "-t", "60.05", "-ac", "1", "-ar", "16000", "-f", "s16le", "pipe:1"], ct);
            if (pcm.Length == 0 || pcm.Length > BytesPerSecond * 60)
                throw new InvalidDataException("A voice clip must contain audio and be no longer than 60 seconds.");

            var output = await RunAsync(pcm, MaxUploadBytes,
                ["-f", "s16le", "-ar", "16000", "-ac", "1", "-i", "pipe:0",
                 "-map_metadata", "-1", "-c:a", "libmp3lame", "-b:a", "32k",
                 "-write_xing", "0", "-id3v2_version", "0", "-f", "mp3", "pipe:1"], ct);
            if (output.Length == 0)
                throw new InvalidDataException("The voice clip could not be encoded.");
            return output;
        }
        finally
        {
            processing.Release();
        }
    }

    private static async Task<byte[]> RunAsync(byte[] input, int outputLimit, string[] arguments, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "ffmpeg",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-xerror", "-protocol_whitelist", "pipe" }.Concat(arguments))
            process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        using var registration = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        var write = WriteInputAsync(process, input, timeout.Token);
        try
        {
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (output.Length + count > outputLimit)
                    throw new InvalidDataException("The processed voice clip is too large.");
                await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            }
            await write;
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode != 0)
                throw new InvalidDataException("The recording could not be decoded or encoded.");
            return output.ToArray();
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static async Task WriteInputAsync(Process process, byte[] input, CancellationToken ct)
    {
        await process.StandardInput.BaseStream.WriteAsync(input, ct);
        await process.StandardInput.BaseStream.DisposeAsync();
    }

    public void Dispose() => processing.Dispose();
}
