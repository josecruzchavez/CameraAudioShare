using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;
using OpenCvSharp;

namespace ShareCameraAudioSender;

internal sealed class WindowsMediaCaptureCamera : IAsyncDisposable
{
    private const double VideoFrameRate = 60;
    private readonly MediaCapture capture;
    private readonly MediaFrameReader frameReader;
    private readonly SynchronizationContext? ownerContext;
    private readonly int outputWidth;
    private readonly int outputHeight;
    private readonly Channel<byte[]> frames = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(2)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
    private int handlingFrame;
    private int frameWidth;
    private int frameHeight;

    private WindowsMediaCaptureCamera(
        MediaCapture capture,
        MediaFrameReader frameReader,
        SynchronizationContext? ownerContext,
        int outputWidth,
        int outputHeight,
        int frameWidth,
        int frameHeight)
    {
        this.capture = capture;
        this.frameReader = frameReader;
        this.ownerContext = ownerContext;
        this.outputWidth = outputWidth;
        this.outputHeight = outputHeight;
        this.frameWidth = frameWidth;
        this.frameHeight = frameHeight;
    }

    public int FrameWidth => Volatile.Read(ref frameWidth);
    public int FrameHeight => Volatile.Read(ref frameHeight);

    public static Task<WindowsMediaCaptureCamera> OpenAsync(
        string cameraName,
        int outputWidth,
        int outputHeight,
        SynchronizationContext? ownerContext,
        CancellationToken cancellationToken)
    {
        if (ownerContext is null || ReferenceEquals(SynchronizationContext.Current, ownerContext))
        {
            return OpenOnCurrentContextAsync(
                cameraName, outputWidth, outputHeight, ownerContext, cancellationToken);
        }

        var completion = new TaskCompletionSource<WindowsMediaCaptureCamera>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ownerContext.Post(async _ =>
        {
            try
            {
                var camera = await OpenOnCurrentContextAsync(
                    cameraName,
                    outputWidth,
                    outputHeight,
                    ownerContext,
                    cancellationToken);
                completion.TrySetResult(camera);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }, null);
        return completion.Task;
    }

    private static async Task<WindowsMediaCaptureCamera> OpenOnCurrentContextAsync(
        string cameraName,
        int outputWidth,
        int outputHeight,
        SynchronizationContext? ownerContext,
        CancellationToken cancellationToken)
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)
            .AsTask(cancellationToken);
        var device = devices.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, cameraName, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(candidate =>
                NormalizeCameraName(candidate.Name) == NormalizeCameraName(cameraName))
            ?? devices.FirstOrDefault(candidate =>
            {
                var candidateName = NormalizeCameraName(candidate.Name);
                var selectedName = NormalizeCameraName(cameraName);
                return candidateName.Length >= 10 &&
                    selectedName.Length >= 10 &&
                    (candidateName.Contains(selectedName, StringComparison.Ordinal) ||
                     selectedName.Contains(candidateName, StringComparison.Ordinal));
            });
        if (device is null)
        {
            var availableNames = string.Join(", ", devices.Select(candidate => candidate.Name));
            throw new InvalidOperationException(
                $"Windows Media Capture no encontró la cámara «{cameraName}». " +
                $"Nombres disponibles: {(availableNames.Length == 0 ? "ninguno" : availableNames)}.");
        }

        var capture = new MediaCapture();
        MediaFrameReader? frameReader = null;
        try
        {
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = device.Id,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly
            };
            await capture.InitializeAsync(settings).AsTask(cancellationToken);

            var source = capture.FrameSources.Values.FirstOrDefault(candidate =>
                candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                ?? throw new InvalidOperationException(
                    $"Windows Media Capture no encontró una fuente de video para «{cameraName}».");

            var supportedFormats = source.SupportedFormats;
            var selectedFormat = supportedFormats
                .Where(format =>
                    format.VideoFormat.Width == outputWidth &&
                    format.VideoFormat.Height == outputHeight)
                .OrderBy(format => Math.Abs(GetFrameRate(format) - VideoFrameRate))
                .ThenBy(GetFrameRate)
                .FirstOrDefault()
                ?? supportedFormats
                    .Where(format =>
                        format.VideoFormat.Width <= outputWidth &&
                        format.VideoFormat.Height <= outputHeight)
                    .OrderByDescending(format =>
                        (long)format.VideoFormat.Width * format.VideoFormat.Height)
                    .ThenBy(format => Math.Abs(GetFrameRate(format) - VideoFrameRate))
                    .ThenBy(GetFrameRate)
                    .FirstOrDefault()
                ?? supportedFormats
                    .Where(format =>
                        format.VideoFormat.Width >= outputWidth &&
                        format.VideoFormat.Height >= outputHeight)
                    .OrderBy(format =>
                        (long)format.VideoFormat.Width * format.VideoFormat.Height)
                    .ThenBy(format => Math.Abs(GetFrameRate(format) - VideoFrameRate))
                    .ThenBy(GetFrameRate)
                    .FirstOrDefault();
            if (selectedFormat is not null)
            {
                await source.SetFormatAsync(selectedFormat).AsTask(cancellationToken);
            }

            frameReader = await capture.CreateFrameReaderAsync(
                source,
                MediaEncodingSubtypes.Bgra8).AsTask(cancellationToken);
            frameReader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;

            var currentFormat = selectedFormat ?? source.CurrentFormat;
            var camera = new WindowsMediaCaptureCamera(
                capture,
                frameReader,
                ownerContext,
                outputWidth,
                outputHeight,
                checked((int)(currentFormat?.VideoFormat.Width ?? 0)),
                checked((int)(currentFormat?.VideoFormat.Height ?? 0)));
            frameReader.FrameArrived += camera.OnFrameArrived;
            var startStatus = await frameReader.StartAsync().AsTask(cancellationToken);
            if (startStatus != MediaFrameReaderStartStatus.Success)
            {
                throw new InvalidOperationException(
                    $"Windows Media Capture no pudo iniciar la cámara «{cameraName}»: {startStatus}.");
            }

            return camera;
        }
        catch
        {
            frameReader?.Dispose();
            capture.Dispose();
            throw;
        }
    }

    public ValueTask<byte[]> ReadFrameAsync(CancellationToken cancellationToken) =>
        frames.Reader.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync() => new(DisposeOnOwnerContextAsync());

    private Task DisposeOnOwnerContextAsync()
    {
        if (ownerContext is null)
        {
            return StopCaptureAsync();
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ownerContext.Post(async _ =>
        {
            try
            {
                await StopCaptureAsync();
                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }, null);
        return completion.Task;
    }

    private async Task StopCaptureAsync()
    {
        frameReader.FrameArrived -= OnFrameArrived;
        try
        {
            await frameReader.StopAsync().AsTask();
        }
        finally
        {
            frameReader.Dispose();
            capture.Dispose();
            frames.Writer.TryComplete();
        }
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (Interlocked.Exchange(ref handlingFrame, 1) != 0)
        {
            return;
        }

        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            using var sourceBitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (sourceBitmap is null)
            {
                return;
            }
            Volatile.Write(ref frameWidth, sourceBitmap.PixelWidth);
            Volatile.Write(ref frameHeight, sourceBitmap.PixelHeight);

            using var bitmap = SoftwareBitmap.Convert(
                sourceBitmap,
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore);
            var bufferSize = checked((uint)(bitmap.PixelWidth * bitmap.PixelHeight * 4));
            var pixelBuffer = new Windows.Storage.Streams.Buffer(bufferSize);
            bitmap.CopyToBuffer(pixelBuffer);
            using var dataReader = DataReader.FromBuffer(pixelBuffer);
            var pixels = new byte[checked((int)pixelBuffer.Length)];
            dataReader.ReadBytes(pixels);

            var pixelHandle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                using var bgra = Mat.FromPixelData(
                    bitmap.PixelHeight,
                    bitmap.PixelWidth,
                    MatType.CV_8UC4,
                    pixelHandle.AddrOfPinnedObject());
                using var bgr = new Mat();
                using var resized = new Mat();
                Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
                Cv2.Resize(bgr, resized, new OpenCvSharp.Size(outputWidth, outputHeight));
                if (!Cv2.ImEncode(".jpg", resized, out var jpegFrame))
                {
                    throw new InvalidOperationException(
                        "Windows Media Capture no pudo codificar un cuadro JPEG.");
                }

                frames.Writer.TryWrite(jpegFrame);
            }
            finally
            {
                pixelHandle.Free();
            }

        }
        catch (Exception exception)
        {
            frames.Writer.TryComplete(exception);
        }
        finally
        {
            Interlocked.Exchange(ref handlingFrame, 0);
        }
    }

    private static string NormalizeCameraName(string name)
    {
        var normalized = name.Trim();
        if (normalized.StartsWith("Camera (", StringComparison.OrdinalIgnoreCase) &&
            normalized.EndsWith(')'))
        {
            normalized = normalized[8..^1];
        }
        else if (normalized.StartsWith("Camera ", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[7..];
        }

        if (normalized.EndsWith(" Camera", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^7];
        }

        return new string(normalized
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());
    }

    private static double GetFrameRate(MediaFrameFormat format)
    {
        var frameRate = format.FrameRate;
        return frameRate.Denominator == 0
            ? 0
            : frameRate.Numerator / (double)frameRate.Denominator;
    }
}
