using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading.Channels;
using DirectShowLib;
using OpenCvSharp;

namespace ShareCameraAudioSender;

internal sealed class DirectShowMediaCaptureCamera : ISampleGrabberCB, IDisposable
{
    private readonly int outputWidth;
    private readonly int outputHeight;
    private readonly Channel<byte[]> frames = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(2)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
    private IFilterGraph2? graph;
    private ICaptureGraphBuilder2? graphBuilder;
    private IBaseFilter? sourceFilter;
    private IBaseFilter? sampleGrabberFilter;
    private IBaseFilter? nullRenderer;
    private ISampleGrabber? sampleGrabber;
    private IMediaControl? mediaControl;
    private int frameWidth;
    private int frameHeight;
    private int frameStride;
    private bool flipVertical;

    private DirectShowMediaCaptureCamera(int outputWidth, int outputHeight)
    {
        this.outputWidth = outputWidth;
        this.outputHeight = outputHeight;
    }

    public int FrameWidth => frameWidth;
    public int FrameHeight => frameHeight;

    public static DirectShowMediaCaptureCamera Open(
        string cameraName,
        int outputWidth,
        int outputHeight)
    {
        var camera = new DirectShowMediaCaptureCamera(outputWidth, outputHeight);
        try
        {
            camera.Initialize(cameraName);
            return camera;
        }
        catch
        {
            camera.Dispose();
            throw;
        }
    }

    public ValueTask<byte[]> ReadFrameAsync(CancellationToken cancellationToken) =>
        ReadAndEncodeFrameAsync(cancellationToken);

    public int SampleCB(double sampleTime, IMediaSample sample) => 0;

    public int BufferCB(double sampleTime, IntPtr buffer, int bufferLength)
    {
        try
        {
            var requiredLength = checked(frameStride * frameHeight);
            if (bufferLength < requiredLength)
            {
                throw new InvalidDataException(
                    $"DirectShow entregó {bufferLength} bytes; se esperaban {requiredLength}.");
            }

            var pixels = new byte[requiredLength];
            Marshal.Copy(buffer, pixels, 0, requiredLength);
            frames.Writer.TryWrite(pixels);
        }
        catch (Exception exception)
        {
            frames.Writer.TryComplete(exception);
        }

        return 0;
    }

    public void Dispose()
    {
        frames.Writer.TryComplete();
        try
        {
            mediaControl?.Stop();
            sampleGrabber?.SetCallback(null, 1);
        }
        finally
        {
            ReleaseComObject(sampleGrabberFilter);
            sampleGrabber = null;
            sampleGrabberFilter = null;
            ReleaseComObject(sourceFilter);
            sourceFilter = null;
            ReleaseComObject(nullRenderer);
            nullRenderer = null;
            ReleaseComObject(graphBuilder);
            graphBuilder = null;
            ReleaseComObject(graph);
            graph = null;
            mediaControl = null;
        }
    }

    private void Initialize(string cameraName)
    {
        var devices = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice);
        var device = devices.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, cameraName, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(candidate =>
                NormalizeCameraName(candidate.Name) == NormalizeCameraName(cameraName));
        if (device is null)
        {
            throw new InvalidOperationException(
                $"DirectShow no encontró la cámara «{cameraName}».");
        }

        graph = (IFilterGraph2)new FilterGraph();
        graphBuilder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();
        DsError.ThrowExceptionForHR(graphBuilder.SetFiltergraph(graph));

        var moniker = device.Mon;
        try
        {
            var filterId = typeof(IBaseFilter).GUID;
            moniker.BindToObject(null!, null!, ref filterId, out var filterObject);
            sourceFilter = (IBaseFilter)filterObject;
        }
        finally
        {
            ReleaseComObject(moniker);
        }

        DsError.ThrowExceptionForHR(graph.AddFilter(sourceFilter, cameraName));
        sampleGrabber = (ISampleGrabber)new SampleGrabber();
        sampleGrabberFilter = (IBaseFilter)sampleGrabber;
        DsError.ThrowExceptionForHR(graph.AddFilter(sampleGrabberFilter, "Frame Grabber"));
        nullRenderer = (IBaseFilter)new NullRenderer();
        DsError.ThrowExceptionForHR(graph.AddFilter(nullRenderer, "Null Renderer"));

        var requestedType = new AMMediaType
        {
            majorType = MediaType.Video,
            subType = MediaSubType.RGB32,
            formatType = DirectShowLib.FormatType.VideoInfo
        };
        try
        {
            DsError.ThrowExceptionForHR(sampleGrabber.SetMediaType(requestedType));
        }
        finally
        {
            DsUtils.FreeAMMediaType(requestedType);
        }

        DsError.ThrowExceptionForHR(sampleGrabber.SetOneShot(false));
        DsError.ThrowExceptionForHR(sampleGrabber.SetBufferSamples(false));
        DsError.ThrowExceptionForHR(sampleGrabber.SetCallback(this, 1));

        var renderResult = graphBuilder.RenderStream(
            PinCategory.Capture,
            MediaType.Video,
            sourceFilter,
            sampleGrabberFilter,
            nullRenderer);
        if (renderResult < 0)
        {
            renderResult = graphBuilder.RenderStream(
                PinCategory.Preview,
                MediaType.Video,
                sourceFilter,
                sampleGrabberFilter,
                nullRenderer);
        }
        DsError.ThrowExceptionForHR(renderResult);

        var connectedType = new AMMediaType();
        try
        {
            DsError.ThrowExceptionForHR(sampleGrabber.GetConnectedMediaType(connectedType));
            if (connectedType.formatType == DirectShowLib.FormatType.VideoInfo)
            {
                var header = Marshal.PtrToStructure<VideoInfoHeader>(connectedType.formatPtr)
                    ?? throw new InvalidDataException("DirectShow no informó el encabezado del video.");
                var bitmapInfo = header.BmiHeader
                    ?? throw new InvalidDataException("DirectShow no informó el formato de bitmap.");
                frameWidth = bitmapInfo.Width;
                frameHeight = Math.Abs(bitmapInfo.Height);
                flipVertical = bitmapInfo.Height > 0;
            }
            else if (connectedType.formatType == DirectShowLib.FormatType.VideoInfo2)
            {
                var header = Marshal.PtrToStructure<VideoInfoHeader2>(connectedType.formatPtr)
                    ?? throw new InvalidDataException("DirectShow no informó el encabezado del video.");
                var bitmapInfo = header.BmiHeader
                    ?? throw new InvalidDataException("DirectShow no informó el formato de bitmap.");
                frameWidth = bitmapInfo.Width;
                frameHeight = Math.Abs(bitmapInfo.Height);
                flipVertical = bitmapInfo.Height > 0;
            }

            if (frameWidth <= 0 || frameHeight <= 0)
            {
                throw new InvalidDataException("DirectShow no informó las dimensiones del video.");
            }
            frameStride = checked(frameWidth * 4);
        }
        finally
        {
            DsUtils.FreeAMMediaType(connectedType);
        }

        mediaControl = (IMediaControl)graph;
        DsError.ThrowExceptionForHR(mediaControl.Run());
    }

    private async ValueTask<byte[]> ReadAndEncodeFrameAsync(CancellationToken cancellationToken)
    {
        var pixels = await frames.Reader.ReadAsync(cancellationToken);
        var pixelHandle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var bottomUp = Mat.FromPixelData(
                frameHeight,
                frameWidth,
                MatType.CV_8UC4,
                pixelHandle.AddrOfPinnedObject(),
                frameStride);
            using var topDown = new Mat();
            using var bgr = new Mat();
            using var resized = new Mat();
            var oriented = bottomUp;
            if (flipVertical)
            {
                Cv2.Flip(bottomUp, topDown, FlipMode.X);
                oriented = topDown;
            }
            Cv2.CvtColor(oriented, bgr, ColorConversionCodes.BGRA2BGR);
            Cv2.Resize(bgr, resized, new OpenCvSharp.Size(outputWidth, outputHeight));
            if (!Cv2.ImEncode(".jpg", resized, out var jpegFrame))
            {
                throw new InvalidOperationException("No se pudo codificar el cuadro DirectShow.");
            }

            return jpegFrame;
        }
        finally
        {
            pixelHandle.Free();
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

        return new string(normalized
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }
}
