using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;

namespace ShareCameraAudioSender;

internal readonly record struct CapturedVideoFrame(
    byte[] Payload,
    long TimestampMicroseconds,
    long CapturedTimestamp);

internal readonly record struct EncodedVideoFrame(
    byte[] Payload,
    long TimestampMicroseconds,
    long CapturedTimestamp);

internal sealed class FfmpegH264Encoder : IDisposable
{
    private const int MaximumAccessUnitLength = 8 * 1024 * 1024;
    private readonly Process process;
    private readonly Stream input;
    private readonly Stream output;
    private readonly Task<string> errorOutput;
    private readonly ConcurrentQueue<CapturedVideoFrame> submittedFrames = new();
    private int disposed;

    public FfmpegH264Encoder(int width, int height, int frameRate)
    {
        var executable = FindFfmpegExecutable();
        var bitRate = width >= 1920 ? 8_000_000 : 4_000_000;
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
        {
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-f", "image2pipe",
            "-c:v", "mjpeg",
            "-framerate", frameRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", "pipe:0",
            "-an",
            "-c:v", "h264_nvenc",
            "-preset", "p4",
            "-tune", "ll",
            "-rc", "cbr",
            "-b:v", bitRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-maxrate", bitRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-bufsize", (bitRate / 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-g", frameRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-bf", "0",
            "-forced-idr", "1",
            "-f", "h264",
            "-bsf:v", "h264_metadata=aud=insert",
            "pipe:1"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("FFmpeg no pudo iniciar el encoder H.264 NVENC.");
        }

        input = process.StandardInput.BaseStream;
        output = process.StandardOutput.BaseStream;
        errorOutput = process.StandardError.ReadToEndAsync();
    }

    public async Task RunAsync(
        ChannelReader<CapturedVideoFrame> frames,
        Action<CapturedVideoFrame> frameDequeued,
        Func<EncodedVideoFrame, CancellationToken, Task> sendEncodedFrame,
        CancellationToken cancellationToken)
    {
        using var pipelineCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var inputTask = WriteFramesAsync(frames, frameDequeued, pipelineCancellation.Token);
        var outputTask = ReadAccessUnitsAsync(sendEncodedFrame, pipelineCancellation.Token);
        try
        {
            var completedTask = await Task.WhenAny(inputTask, outputTask);
            if (completedTask.IsFaulted || completedTask.IsCanceled ||
                (!cancellationToken.IsCancellationRequested && completedTask == outputTask))
            {
                pipelineCancellation.Cancel();
                StopProcess();
            }

            try
            {
                await Task.WhenAll(inputTask, outputTask);
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested &&
                completedTask == outputTask &&
                completedTask.IsCompletedSuccessfully)
            {
                var details = await errorOutput;
                throw new InvalidOperationException(
                    $"FFmpeg dejó de producir video H.264. {details.Trim()}");
            }

            if (!cancellationToken.IsCancellationRequested && process.ExitCode != 0)
            {
                var details = await errorOutput;
                throw new InvalidOperationException(
                    $"FFmpeg H.264 NVENC terminó con código {process.ExitCode}. {details.Trim()}");
            }
        }
        finally
        {
            pipelineCancellation.Cancel();
            StopProcess();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        StopProcess();
        process.Dispose();
    }

    private async Task WriteFramesAsync(
        ChannelReader<CapturedVideoFrame> frames,
        Action<CapturedVideoFrame> frameDequeued,
        CancellationToken cancellationToken)
    {
        try
        {
            while (await frames.WaitToReadAsync(cancellationToken))
            {
                while (frames.TryRead(out var frame))
                {
                    frameDequeued(frame);
                    submittedFrames.Enqueue(frame);
                    await input.WriteAsync(frame.Payload, cancellationToken);
                }
            }
        }
        finally
        {
            try
            {
                input.Close();
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task ReadAccessUnitsAsync(
        Func<EncodedVideoFrame, CancellationToken, Task> sendEncodedFrame,
        CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(64 * 1024);
        var readBuffer = new byte[64 * 1024];
        while (true)
        {
            var bytesRead = await output.ReadAsync(readBuffer, cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            for (var index = 0; index < bytesRead; index++)
            {
                buffer.Add(readBuffer[index]);
            }

            while (TryTakeAccessUnit(buffer, out var accessUnit))
            {
                await SendAccessUnitAsync(accessUnit, sendEncodedFrame, cancellationToken);
            }

            if (buffer.Count > MaximumAccessUnitLength)
            {
                throw new InvalidDataException(
                    "FFmpeg no produjo delimitadores de unidades H.264 dentro del tamaño permitido.");
            }
        }

        if (buffer.Count > 0)
        {
            await SendAccessUnitAsync(buffer.ToArray(), sendEncodedFrame, cancellationToken);
        }
    }

    private async Task SendAccessUnitAsync(
        byte[] accessUnit,
        Func<EncodedVideoFrame, CancellationToken, Task> sendEncodedFrame,
        CancellationToken cancellationToken)
    {
        if (!submittedFrames.TryDequeue(out var capturedFrame))
        {
            throw new InvalidDataException(
                "FFmpeg produjo una unidad H.264 sin un cuadro de origen correspondiente.");
        }

        await sendEncodedFrame(
            new EncodedVideoFrame(
                accessUnit,
                capturedFrame.TimestampMicroseconds,
                capturedFrame.CapturedTimestamp),
            cancellationToken);
    }

    private static bool TryTakeAccessUnit(List<byte> buffer, out byte[] accessUnit)
    {
        var accessUnitBoundaries = new List<int>(2);
        for (var index = 0; index + 4 < buffer.Count; index++)
        {
            var startCodeLength = GetStartCodeLength(buffer, index);
            if (startCodeLength == 0)
            {
                continue;
            }

            var nalHeaderIndex = index + startCodeLength;
            if ((buffer[nalHeaderIndex] & 0x1F) == 9)
            {
                accessUnitBoundaries.Add(index);
                if (accessUnitBoundaries.Count == 2)
                {
                    var boundary = accessUnitBoundaries[1];
                    accessUnit = buffer.GetRange(0, boundary).ToArray();
                    buffer.RemoveRange(0, boundary);
                    return true;
                }
            }

            index += startCodeLength - 1;
        }

        accessUnit = Array.Empty<byte>();
        return false;
    }

    private static int GetStartCodeLength(IReadOnlyList<byte> buffer, int index)
    {
        if (index + 3 < buffer.Count &&
            buffer[index] == 0 &&
            buffer[index + 1] == 0 &&
            buffer[index + 2] == 0 &&
            buffer[index + 3] == 1)
        {
            return 4;
        }

        if (index + 2 < buffer.Count &&
            buffer[index] == 0 &&
            buffer[index + 1] == 0 &&
            buffer[index + 2] == 1)
        {
            return 3;
        }

        return 0;
    }

    private void StopProcess()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private static string FindFfmpegExecutable()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("GDW_FFMPEG_PATH"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")
        };
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            foreach (var directory in path.Split(Path.PathSeparator))
            {
                var candidate = Path.Combine(directory, "ffmpeg.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException(
            "No se encontró ffmpeg.exe. Instala una distribución que incluya h264_nvenc " +
            "o configúrala en GDW_FFMPEG_PATH.");
    }
}
