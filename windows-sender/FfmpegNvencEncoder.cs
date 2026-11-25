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

internal sealed class FfmpegNvencEncoder : IDisposable
{
    private const int MaximumAccessUnitLength = 8 * 1024 * 1024;
    private const int IvfFileHeaderLength = 32;
    private const int IvfFrameHeaderLength = 12;
    private readonly Process process;
    private readonly Stream input;
    private readonly Stream output;
    private readonly Task<string> errorOutput;
    private readonly ConcurrentQueue<CapturedVideoFrame> submittedFrames = new();
    private readonly VideoEncoding encoding;
    private readonly int width;
    private readonly int height;
    private int disposed;

    public FfmpegNvencEncoder(
        VideoEncoding encoding,
        int width,
        int height,
        int frameRate)
    {
        if (encoding is not (VideoEncoding.H264Nvenc or VideoEncoding.Av1Nvenc))
        {
            throw new ArgumentOutOfRangeException(nameof(encoding));
        }

        this.encoding = encoding;
        this.width = width;
        this.height = height;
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
        var arguments = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-f", "image2pipe",
            "-c:v", "mjpeg",
            "-framerate", frameRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", "pipe:0",
            "-an",
            "-c:v", encoding == VideoEncoding.H264Nvenc ? "h264_nvenc" : "av1_nvenc"
        };
        if (encoding == VideoEncoding.Av1Nvenc)
        {
            arguments.AddRange(["-pix_fmt", "nv12"]);
        }

        arguments.AddRange(
        [
            "-preset", "p4",
            "-tune", encoding == VideoEncoding.H264Nvenc ? "ll" : "ull",
            "-rc", "cbr",
            "-b:v", bitRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-maxrate", bitRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-bufsize", (bitRate / 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-g", frameRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-bf", "0",
            "-forced-idr", "1"
        ]);
        if (encoding == VideoEncoding.H264Nvenc)
        {
            arguments.AddRange(["-f", "h264", "-bsf:v", "h264_metadata=aud=insert"]);
        }
        else
        {
            arguments.AddRange(["-zerolatency", "1", "-f", "ivf"]);
        }
        arguments.Add("pipe:1");

        foreach (var argument in arguments)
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
        var outputTask = ReadEncodedFramesAsync(sendEncodedFrame, pipelineCancellation.Token);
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
                    $"FFmpeg dejó de producir video {CodecName}. {details.Trim()}");
            }

            if (!cancellationToken.IsCancellationRequested && process.ExitCode != 0)
            {
                var details = await errorOutput;
                throw new InvalidOperationException(
                    $"FFmpeg {CodecName} terminó con código {process.ExitCode}. {details.Trim()}");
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

    private async Task ReadEncodedFramesAsync(
        Func<EncodedVideoFrame, CancellationToken, Task> sendEncodedFrame,
        CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(64 * 1024);
        var readBuffer = new byte[64 * 1024];
        var ivfHeaderConsumed = false;
        var encodedFrameCount = 0;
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

            while (TryTakeEncodedFrame(buffer, ref ivfHeaderConsumed, out var encodedFrame))
            {
                encodedFrameCount++;
                await SendEncodedFrameAsync(encodedFrame, sendEncodedFrame, cancellationToken);
            }

            if (buffer.Count > MaximumAccessUnitLength + IvfFileHeaderLength + IvfFrameHeaderLength)
            {
                throw new InvalidDataException(
                    $"FFmpeg no produjo delimitadores de cuadros {CodecName} dentro del tamaño permitido.");
            }
        }

        if (encoding == VideoEncoding.H264Nvenc && buffer.Count > 0)
        {
            await SendEncodedFrameAsync(buffer.ToArray(), sendEncodedFrame, cancellationToken);
        }
        else if (encoding == VideoEncoding.Av1Nvenc &&
                 (buffer.Count > 0 || (ivfHeaderConsumed && encodedFrameCount == 0)))
        {
            throw new InvalidDataException("FFmpeg produjo un flujo IVF incompleto para AV1.");
        }
    }

    private async Task SendEncodedFrameAsync(
        byte[] encodedFrame,
        Func<EncodedVideoFrame, CancellationToken, Task> sendEncodedFrame,
        CancellationToken cancellationToken)
    {
        if (!submittedFrames.TryDequeue(out var capturedFrame))
        {
            throw new InvalidDataException(
                $"FFmpeg produjo un cuadro {CodecName} sin un cuadro de origen correspondiente.");
        }

        await sendEncodedFrame(
            new EncodedVideoFrame(
                encodedFrame,
                capturedFrame.TimestampMicroseconds,
                capturedFrame.CapturedTimestamp),
            cancellationToken);
    }

    private bool TryTakeEncodedFrame(
        List<byte> buffer,
        ref bool ivfHeaderConsumed,
        out byte[] encodedFrame)
    {
        if (encoding == VideoEncoding.Av1Nvenc)
        {
            return TryTakeIvfFrame(buffer, ref ivfHeaderConsumed, out encodedFrame);
        }

        var hasAccessUnit = TryTakeAccessUnit(buffer, out encodedFrame);
        if (!hasAccessUnit && buffer.Count > MaximumAccessUnitLength)
        {
            throw new InvalidDataException(
                "FFmpeg no produjo delimitadores de unidades H.264 dentro del tamaño permitido.");
        }

        return hasAccessUnit;
    }

    private bool TryTakeIvfFrame(
        List<byte> buffer,
        ref bool headerConsumed,
        out byte[] encodedFrame)
    {
        if (!headerConsumed)
        {
            if (buffer.Count < IvfFileHeaderLength)
            {
                encodedFrame = Array.Empty<byte>();
                return false;
            }

            if (buffer[0] != (byte)'D' ||
                buffer[1] != (byte)'K' ||
                buffer[2] != (byte)'I' ||
                buffer[3] != (byte)'F' ||
                ReadUInt16LittleEndian(buffer, 6) != IvfFileHeaderLength ||
                buffer[8] != (byte)'A' ||
                buffer[9] != (byte)'V' ||
                buffer[10] != (byte)'0' ||
                buffer[11] != (byte)'1' ||
                ReadUInt16LittleEndian(buffer, 12) != width ||
                ReadUInt16LittleEndian(buffer, 14) != height)
            {
                throw new InvalidDataException(
                    "FFmpeg produjo una cabecera IVF AV1 inválida o con resolución inesperada.");
            }

            buffer.RemoveRange(0, IvfFileHeaderLength);
            headerConsumed = true;
        }

        if (buffer.Count < IvfFrameHeaderLength)
        {
            encodedFrame = Array.Empty<byte>();
            return false;
        }

        var frameLength = ReadUInt32LittleEndian(buffer, 0);
        if (frameLength == 0 || frameLength > MaximumAccessUnitLength)
        {
            throw new InvalidDataException(
                $"FFmpeg produjo un cuadro AV1 de tamaño inválido ({frameLength} bytes).");
        }

        var recordLength = IvfFrameHeaderLength + (int)frameLength;
        if (buffer.Count < recordLength)
        {
            encodedFrame = Array.Empty<byte>();
            return false;
        }

        encodedFrame = buffer.GetRange(IvfFrameHeaderLength, (int)frameLength).ToArray();
        buffer.RemoveRange(0, recordLength);
        return true;
    }

    private static ushort ReadUInt16LittleEndian(IReadOnlyList<byte> buffer, int offset)
    {
        return (ushort)(buffer[offset] | buffer[offset + 1] << 8);
    }

    private static uint ReadUInt32LittleEndian(IReadOnlyList<byte> buffer, int offset)
    {
        return (uint)(
            buffer[offset] |
            buffer[offset + 1] << 8 |
            buffer[offset + 2] << 16 |
            buffer[offset + 3] << 24);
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
            "No se encontró ffmpeg.exe. Instala una distribución que incluya h264_nvenc y av1_nvenc " +
            "o configúrala en GDW_FFMPEG_PATH.");
    }

    private string CodecName => encoding == VideoEncoding.H264Nvenc
        ? "H.264 NVENC"
        : "AV1 NVENC";
}
