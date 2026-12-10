using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using NAudio;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using OpenCvSharp;

namespace ShareCameraAudioSender;

internal sealed class MediaCaptureService : IDisposable
{
    private static readonly CameraCaptureProfile[] CameraCaptureProfiles =
    [
        new(VideoCaptureAPIs.DSHOW, "predeterminado", null),
        new(VideoCaptureAPIs.DSHOW, "MJPG", VideoWriter.FourCC('M', 'J', 'P', 'G')),
        new(VideoCaptureAPIs.DSHOW, "YUY2", VideoWriter.FourCC('Y', 'U', 'Y', '2')),
        new(VideoCaptureAPIs.MSMF, "predeterminado", null),
        new(VideoCaptureAPIs.MSMF, "MJPG", VideoWriter.FourCC('M', 'J', 'P', 'G')),
        new(VideoCaptureAPIs.MSMF, "YUY2", VideoWriter.FourCC('Y', 'U', 'Y', '2'))
    ];
    private const byte VideoFrameType = 1;
    private const byte AudioFrameType = 2;
    private const byte H264VideoFrameType = 5;
    private const byte Av1VideoFrameType = 6;
    private const int AudioSampleRate = 48_000;
    private const int AudioChannels = 1;
    private const int AudioBitsPerSample = 16;
    private const int AudioBufferMilliseconds = 20;
    private const int AudioChunkCapacity = 25;
    private const long DiagnosticCounterCycle = 1_000;
    private const int BlackFramesBeforeProfileSwitch = 90;
    private const int VideoFrameRate = 60;
    private static readonly TimeSpan VideoFrameInterval =
        TimeSpan.FromSeconds(1d / VideoFrameRate);
    private readonly PairingClient? session;
    private readonly int? cameraIndex;
    private readonly string? cameraName;
    private readonly string? microphoneEndpointId;
    private readonly VideoEncoding videoEncoding;
    private readonly int videoFrameWidth;
    private readonly int videoFrameHeight;
    private readonly SynchronizationContext? ownerContext;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly object statusLock = new();
    private readonly object audioCaptureLock = new();
    private readonly byte[] fallbackFrame;
    private readonly Channel<CapturedVideoFrame> outgoingVideoFrames;
    private readonly HashSet<int> blackCameraProfiles = new();
    private readonly Stopwatch audioMeterClock = Stopwatch.StartNew();
    private readonly Stopwatch audioDiagnosticsClock = Stopwatch.StartNew();
    private readonly Stopwatch captureMetricsClock = new();
    private string videoStatus;
    private string audioStatus;
    private string audioDiagnosticsStatus = string.Empty;
    private string? captureMetricsBackend;
    private int captureMetricsWidth;
    private int captureMetricsHeight;
    private int captureMetricsFrameCount;
    private int cameraProfileIndex;
    private int previewEnabled;
    private int audioQueueDepth;
    private long audioCapturedBlocks;
    private long audioSentBlocks;
    private long audioDroppedBlocks;
    private long audioQueueDelayTotalTicks;
    private long audioQueueDelaySamples;
    private long audioMaxQueueDelayTicks;
    private long queuedVideoBytes;
    private long videoDroppedFrames;
    private long videoSentFrames;
    private long lastVideoQueueDelayTicks;
    private long maxVideoQueueDelayTicks;
    private long lastVideoSendDurationTicks;
    private long maxVideoSendDurationTicks;
    private long lastVideoSendIntervalTicks;
    private long maxVideoSendIntervalTicks;
    private long lastVideoSendCompletedTimestamp;
    private string currentVideoEncodingStatus;
    private string? windowsCaptureError;
    private string? directShowCaptureError;
    private CancellationTokenSource? activeAudioAttemptCancellation;

    private readonly record struct AudioChunk(byte[] Samples, long CapturedTimestamp);
    public MediaCaptureService(
        PairingClient? session,
        int? cameraIndex,
        string? cameraName,
        string? microphoneEndpointId,
        VideoResolution videoResolution,
        VideoEncoding videoEncoding,
        bool previewEnabled)
    {
        var (width, height) = VideoResolutionInfo.GetDimensions(videoResolution);
        videoFrameWidth = width;
        videoFrameHeight = height;
        this.session = session;
        this.cameraIndex = cameraIndex;
        this.cameraName = cameraName;
        this.microphoneEndpointId = microphoneEndpointId;
        this.videoEncoding = videoEncoding;
        ownerContext = SynchronizationContext.Current;
        this.previewEnabled = previewEnabled ? 1 : 0;
        currentVideoEncodingStatus = videoEncoding switch
        {
            VideoEncoding.H264Nvenc => "H.264 NVENC",
            VideoEncoding.Av1Nvenc => "AV1 NVENC",
            _ => "JPEG"
        };
        outgoingVideoFrames = Channel.CreateBounded<CapturedVideoFrame>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            },
            droppedFrame =>
            {
                Interlocked.Add(ref queuedVideoBytes, -droppedFrame.Payload.Length);
                Interlocked.Increment(ref videoDroppedFrames);
            });
        videoStatus = session is null && !previewEnabled
            ? "Vista previa local apagada."
            : "Preparando video.";
        audioStatus = session is null ? "Preparando micrófono." : "Preparando audio.";
        fallbackFrame = CreateFallbackFrame(videoFrameWidth, videoFrameHeight);
    }

    public event Action<string>? StatusChanged;
    public event Action<string>? CaptureMetricsChanged;
    public event Action<byte[]>? PreviewFrameAvailable;
    public event Action<float>? AudioLevelChanged;

    public void Start()
    {
        AudioLevelChanged?.Invoke(0);
        var cancellationToken = cancellation.Token;
        if (session is not null)
        {
            _ = Task.Run(() => SendVideoFramesSafelyAsync(cancellationToken));
        }
        _ = Task.Run(() => CaptureVideoSafelyAsync(cancellationToken));
        _ = Task.Run(() => CaptureAudioSafelyAsync(cancellationToken));
    }

    public void SetCameraPreviewEnabled(bool enabled)
    {
        Interlocked.Exchange(ref previewEnabled, enabled ? 1 : 0);
        if (enabled)
        {
            SetVideoStatus(session is null
                ? "Iniciando vista previa local."
                : "Vista previa activa; iniciando la cámara física.");
        }
        else
        {
            SetVideoStatus("Vista previa apagada.");
        }

        CaptureMetricsChanged?.Invoke(enabled ? "Esperando cuadros..." : "Vista previa apagada.");
    }

    public void RestartAudioCapture()
    {
        lock (audioCaptureLock)
        {
            if (activeAudioAttemptCancellation is null)
            {
                SetAudioStatus("No hay una captura activa de micrófono para reiniciar.");
                return;
            }

            activeAudioAttemptCancellation.Cancel();
        }

        SetAudioStatus("Reiniciando la captura del micrófono...");
    }

    public void Dispose()
    {
        cancellation.Cancel();
        cancellation.Dispose();
    }

    private async Task CaptureVideoAsync(CancellationToken cancellationToken)
    {
        var windowsCaptureAttempted = false;
        var directShowCaptureAttempted = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!ShouldCaptureVideo)
            {
                await Task.Delay(100, cancellationToken);
                continue;
            }

            if (!windowsCaptureAttempted && !string.IsNullOrWhiteSpace(cameraName))
            {
                windowsCaptureAttempted = true;
                try
                {
                    SetVideoStatus($"Iniciando captura nativa de Windows para «{cameraName}»...");
                    await CaptureVideoWithWindowsMediaCaptureAsync(cameraName, cancellationToken);
                    windowsCaptureAttempted = false;
                    directShowCaptureAttempted = false;
                    continue;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    windowsCaptureError = exception is ChannelClosedException
                        {
                            InnerException: not null
                        } closedChannel
                            ? closedChannel.InnerException?.Message ?? exception.Message
                            : exception.Message;
                    SetVideoStatus(
                        $"La captura nativa de Windows no pudo iniciar «{cameraName}». Probando OpenCV.");
                }
            }

            if (!directShowCaptureAttempted && !string.IsNullOrWhiteSpace(cameraName))
            {
                directShowCaptureAttempted = true;
                try
                {
                    SetVideoStatus($"Iniciando DirectShow por nombre para «{cameraName}»...");
                    await CaptureVideoWithDirectShowAsync(cameraName, cancellationToken);
                    windowsCaptureAttempted = false;
                    directShowCaptureAttempted = false;
                    continue;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    directShowCaptureError = exception is ChannelClosedException
                        {
                            InnerException: not null
                        } closedChannel
                            ? closedChannel.InnerException?.Message ?? exception.Message
                            : exception.Message;
                    SetVideoStatus(
                        $"DirectShow por nombre no pudo iniciar «{cameraName}». Probando OpenCV.");
                }
            }

            if (cameraIndex is null)
            {
                if (session is null)
                {
                    SetVideoStatus("No hay cámara seleccionada para la vista previa.");
                    if (Volatile.Read(ref previewEnabled) != 0)
                    {
                        PreviewFrameAvailable?.Invoke(fallbackFrame);
                    }
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
                else
                {
                    SetVideoStatus("No hay cámara seleccionada; enviando una imagen genérica.");
                    await SendFallbackFramesAsync(fallbackFrame, cancellationToken);
                }
                continue;
            }

            var fallbackRequired = false;
            var previewStopped = false;
            var profile = CameraCaptureProfiles[cameraProfileIndex];
            var backend = profile.Backend;
            try
            {
                using var capture = new VideoCapture(cameraIndex.Value, backend);
                if (!capture.IsOpened())
                {
                    SetVideoStatus(session is null
                        ? $"No se pudo abrir la cámara para la vista previa con {backend}; probando otro backend."
                        : $"No se pudo abrir la cámara con {backend}; probando otro backend.");
                        AdvanceCameraProfile();
                    fallbackRequired = true;
                }
                else
                {
                        if (profile.FourCC is int fourCC && !capture.Set(VideoCaptureProperties.FourCC, fourCC))
                        {
                            SetVideoStatus(
                                $"La cámara no aceptó el formato {profile.Name} con {backend}; comprobando la señal.");
                        }

                    capture.Set(VideoCaptureProperties.FrameWidth, videoFrameWidth);
                    capture.Set(VideoCaptureProperties.FrameHeight, videoFrameHeight);
                    capture.Set(VideoCaptureProperties.Fps, VideoFrameRate);
                    var capturedWidth = (int)Math.Round(capture.Get(VideoCaptureProperties.FrameWidth));
                    var capturedHeight = (int)Math.Round(capture.Get(VideoCaptureProperties.FrameHeight));
                    var capturedFrameRate = (int)Math.Round(capture.Get(VideoCaptureProperties.Fps));
                    var resolutionStatus = capturedWidth > 0 && capturedHeight > 0
                        ? $"entrada {capturedWidth} × {capturedHeight} a {capturedFrameRate} fps; " +
                          $"salida {videoFrameWidth} × {videoFrameHeight} a {VideoFrameRate} fps"
                        : $"entrada no reportada; salida {videoFrameWidth} × {videoFrameHeight} " +
                          $"a {VideoFrameRate} fps";
                    SetVideoStatus(session is null
                            ? $"Vista previa local mediante {backend} ({profile.Name}, {resolutionStatus})."
                            : $"Capturando y enviando video mediante {backend} ({profile.Name}, {resolutionStatus}).");

                    using var frame = new Mat();
                    using var resized = new Mat();
                    var consecutiveBlackFrames = 0;
                    while (!cancellationToken.IsCancellationRequested && ShouldCaptureVideo)
                    {
                        if (!ShouldCaptureVideo)
                        {
                            previewStopped = true;
                            break;
                        }

                        if (!capture.Read(frame) || frame.Empty())
                        {
                            SetVideoStatus(session is null
                                ? $"La cámara no entrega cuadros para la vista previa con {backend}; probando otro backend."
                                : $"La cámara no entrega cuadros con {backend}; probando otro backend.");
                            AdvanceCameraProfile();
                            fallbackRequired = true;
                            break;
                        }

                        if (!ShouldCaptureVideo)
                        {
                            previewStopped = true;
                            break;
                        }

                        Cv2.Resize(frame, resized, new OpenCvSharp.Size(videoFrameWidth, videoFrameHeight));
                        var averageColor = Cv2.Mean(resized);
                        var isBlackFrame =
                            averageColor.Val0 < 3 && averageColor.Val1 < 3 && averageColor.Val2 < 3;
                        if (isBlackFrame)
                        {
                            consecutiveBlackFrames++;
                            if (consecutiveBlackFrames == 1)
                            {
                                SetVideoStatus(
                                    $"Cuadros negros con {backend} ({profile.Name}); esperando que se estabilice la cámara virtual.");
                            }
                            if (consecutiveBlackFrames == BlackFramesBeforeProfileSwitch)
                            {
                                blackCameraProfiles.Add(cameraProfileIndex);
                                SetVideoStatus(blackCameraProfiles.Count == CameraCaptureProfiles.Length
                                    ? "La cámara entrega cuadros negros con todos los backends y formatos probados. Revisa la compatibilidad de NVIDIA Broadcast con el capturador."
                                    : $"La cámara entrega cuadros negros con {backend} ({profile.Name}); probando otra configuración.");
                                AdvanceCameraProfile();
                                fallbackRequired = true;
                                break;
                            }

                            if (Volatile.Read(ref previewEnabled) != 0)
                            {
                                PreviewFrameAvailable?.Invoke(fallbackFrame);
                            }
                            QueueVideoFrame(fallbackFrame);
                            await Task.Delay(VideoFrameInterval, cancellationToken);
                            continue;
                        }
                        else
                        {
                            if (consecutiveBlackFrames > 0 ||
                                windowsCaptureError is not null ||
                                directShowCaptureError is not null)
                            {
                                blackCameraProfiles.Clear();
                                windowsCaptureError = null;
                                directShowCaptureError = null;
                                SetVideoStatus(session is null
                                    ? $"Vista previa local mediante {backend} ({profile.Name})."
                                    : $"Capturando y enviando video mediante {backend} ({profile.Name}).");
                            }
                            consecutiveBlackFrames = 0;
                        }

                        if (Cv2.ImEncode(".jpg", resized, out var jpegFrame))
                        {
                            if (Volatile.Read(ref previewEnabled) != 0)
                            {
                                PreviewFrameAvailable?.Invoke(jpegFrame);
                            }
                            QueueVideoFrame(jpegFrame);
                            RecordCaptureMetrics(backend.ToString(), videoFrameWidth, videoFrameHeight);
                        }

                        await Task.Delay(VideoFrameInterval, cancellationToken);
                    }
                }
            }
            catch (OpenCVException exception)
            {
                SetVideoStatus(session is null
                    ? $"No se pudo abrir la cámara para la vista previa. {exception.Message}"
                    : $"Cámara no disponible; enviando una imagen genérica. {exception.Message}");
                AdvanceCameraProfile();
                fallbackRequired = true;
            }
            catch (IOException exception)
            {
                SetVideoStatus($"Se detuvo el envío de video: {exception.Message}");
                return;
            }

            if (fallbackRequired && !cancellationToken.IsCancellationRequested && ShouldCaptureVideo)
            {
                if (Volatile.Read(ref previewEnabled) != 0)
                {
                    PreviewFrameAvailable?.Invoke(fallbackFrame);
                }
                QueueVideoFrame(fallbackFrame);
            }

            if (previewStopped)
            {
                windowsCaptureAttempted = false;
                directShowCaptureAttempted = false;
            }

            if (!ShouldCaptureVideo)
            {
                windowsCaptureAttempted = false;
                directShowCaptureAttempted = false;
                continue;
            }

            if (!cancellationToken.IsCancellationRequested && !previewStopped)
            {
                await Task.Delay(
                    fallbackRequired ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(2),
                    cancellationToken);
            }
        }

    }

    private void AdvanceCameraProfile()
    {
        cameraProfileIndex = (cameraProfileIndex + 1) % CameraCaptureProfiles.Length;
    }

    private async Task CaptureVideoWithWindowsMediaCaptureAsync(
        string selectedCameraName,
        CancellationToken cancellationToken)
    {
        await using var camera = await WindowsMediaCaptureCamera.OpenAsync(
            selectedCameraName,
            videoFrameWidth,
            videoFrameHeight,
            ownerContext,
            cancellationToken);
        windowsCaptureError = null;
        directShowCaptureError = null;
        SetVideoStatus($"Capturando «{selectedCameraName}» mediante Windows Media Capture.");

        while (!cancellationToken.IsCancellationRequested &&
               ShouldCaptureVideo)
        {
            using var frameTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            frameTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            byte[] jpegFrame;
            try
            {
                jpegFrame = await camera.ReadFrameAsync(frameTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Windows Media Capture no recibió cuadros de «{selectedCameraName}» en 15 segundos.");
            }

            if (!ShouldCaptureVideo)
            {
                continue;
            }

            if (Volatile.Read(ref previewEnabled) != 0)
            {
                PreviewFrameAvailable?.Invoke(jpegFrame);
            }
            QueueVideoFrame(jpegFrame);
            RecordCaptureMetrics(
                "Windows Media Capture",
                videoFrameWidth,
                videoFrameHeight);
        }
    }

    private async Task CaptureVideoWithDirectShowAsync(
        string selectedCameraName,
        CancellationToken cancellationToken)
    {
        using var camera = DirectShowMediaCaptureCamera.Open(
            selectedCameraName,
            videoFrameWidth,
            videoFrameHeight);
        windowsCaptureError = null;
        directShowCaptureError = null;
        SetVideoStatus($"Capturando «{selectedCameraName}» mediante DirectShow por nombre.");

        while (!cancellationToken.IsCancellationRequested &&
               ShouldCaptureVideo)
        {
            using var frameTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            frameTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            byte[] jpegFrame;
            try
            {
                jpegFrame = await camera.ReadFrameAsync(frameTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"DirectShow no recibió cuadros de «{selectedCameraName}» en 15 segundos.");
            }

            if (!ShouldCaptureVideo)
            {
                continue;
            }

            if (Volatile.Read(ref previewEnabled) != 0)
            {
                PreviewFrameAvailable?.Invoke(jpegFrame);
            }
            QueueVideoFrame(jpegFrame);
            RecordCaptureMetrics(
                "DirectShow",
                videoFrameWidth,
                videoFrameHeight);
        }
    }

    private sealed record CameraCaptureProfile(VideoCaptureAPIs Backend, string Name, int? FourCC);

    private bool ShouldCaptureVideo => Volatile.Read(ref previewEnabled) != 0;

    private async Task SendFallbackFramesAsync(byte[] fallbackFrame, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            QueueVideoFrame(fallbackFrame);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private async Task CaptureAudioAsync(CancellationToken cancellationToken)
    {
        var silence = new byte[AudioSampleRate * AudioChannels * (AudioBitsPerSample / 8) *
            AudioBufferMilliseconds / 1000];

        while (!cancellationToken.IsCancellationRequested)
        {
            if (microphoneEndpointId is null)
            {
                SetAudioStatus(session is null
                    ? "No hay micrófono seleccionado para medir."
                    : "No hay micrófono seleccionado; enviando silencio.");
                await SendSilenceForRetryAsync(silence, cancellationToken);
                continue;
            }

            var chunks = Channel.CreateBounded<AudioChunk>(
                new BoundedChannelOptions(AudioChunkCapacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false
                },
                _ => Interlocked.Increment(ref audioDroppedBlocks));
            var stopped = new TaskCompletionSource<Exception?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using var attemptCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (audioCaptureLock)
            {
                activeAudioAttemptCancellation = attemptCancellation;
            }

            MMDevice? device = null;
            WasapiCapture? input = null;
            var retryAfterSilence = false;
            var restartRequested = false;
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    device = enumerator.GetDevice(microphoneEndpointId);
                }
                input = new SharedWasapiCapture(device, useEventSync: true, AudioBufferMilliseconds)
                {
                    ShareMode = AudioClientShareMode.Shared,
                    WaveFormat = new WaveFormat(AudioSampleRate, AudioBitsPerSample, AudioChannels)
                };
                input.DataAvailable += (_, args) =>
                {
                    if (args.BytesRecorded <= 0)
                    {
                        return;
                    }
                    var chunk = new byte[args.BytesRecorded];
                    Buffer.BlockCopy(args.Buffer, 0, chunk, 0, args.BytesRecorded);
                    Interlocked.Increment(ref audioCapturedBlocks);
                    if (!chunks.Writer.TryWrite(new AudioChunk(chunk, Stopwatch.GetTimestamp())))
                    {
                        Interlocked.Increment(ref audioDroppedBlocks);
                    }
                };
                input.RecordingStopped += (_, args) =>
                {
                    stopped.TrySetResult(args.Exception);
                    chunks.Writer.TryComplete();
                };
                input.StartRecording();
                SetAudioStatus(session is null
                    ? "Micrófono WASAPI activo; midiendo nivel local."
                    : "Capturando por WASAPI y enviando audio.");

                while (await chunks.Reader.WaitToReadAsync(attemptCancellation.Token))
                {
                    while (chunks.Reader.TryRead(out var chunk))
                    {
                        var queueDelay = Stopwatch.GetElapsedTime(chunk.CapturedTimestamp);
                        RecordAudioQueueDelay(queueDelay);
                        PublishAudioLevel(MeasureAudioLevel(chunk.Samples));
                        PublishMediaDiagnostics(chunks.Reader.Count);
                        if (session is not null)
                        {
                            await SendFrameAsync(AudioFrameType, chunk.Samples, cancellationToken);
                            Interlocked.Increment(ref audioSentBlocks);
                            PublishMediaDiagnostics(chunks.Reader.Count);
                        }
                    }
                }

                if (stopped.Task.IsCompleted)
                {
                    var exception = await stopped.Task;
                    SetAudioStatus(session is null
                        ? exception is null
                            ? "Micrófono desconectado; esperando señal."
                            : $"Micrófono desconectado; esperando señal. {exception.Message}"
                        : exception is null
                            ? "Micrófono desconectado; enviando silencio."
                            : $"Micrófono desconectado; enviando silencio. {exception.Message}");
                    retryAfterSilence = true;
                }
            }
            catch (MmException exception)
            {
                SetAudioStatus(session is null
                    ? $"Micrófono no disponible para medir. {exception.Message}"
                    : $"Micrófono no disponible; enviando silencio. {exception.Message}");
                retryAfterSilence = true;
            }
            catch (COMException exception)
            {
                SetAudioStatus(session is null
                    ? $"Micrófono no disponible para medir. {exception.Message}"
                    : $"Micrófono no disponible; enviando silencio. {exception.Message}");
                retryAfterSilence = true;
            }
            catch (IOException exception)
            {
                SetAudioStatus($"Se detuvo el envío de audio: {exception.Message}");
                return;
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested &&
                attemptCancellation.IsCancellationRequested)
            {
                restartRequested = true;
                PublishAudioLevel(0);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            finally
            {
                try
                {
                    if (input is not null)
                    {
                        try
                        {
                            input.StopRecording();
                        }
                        catch (MmException exception)
                        {
                            SetAudioStatus($"No se pudo detener el micrófono: {exception.Message}");
                        }
                        input.Dispose();
                    }
                    device?.Dispose();
                }
                finally
                {
                    lock (audioCaptureLock)
                    {
                        if (ReferenceEquals(activeAudioAttemptCancellation, attemptCancellation))
                        {
                            activeAudioAttemptCancellation = null;
                        }
                    }
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                if (restartRequested)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
                }
                else if (retryAfterSilence)
                {
                    await SendSilenceForRetryAsync(silence, cancellationToken);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                }
            }
        }
    }

    private async Task CaptureVideoSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CaptureVideoAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException exception)
        {
            SetVideoStatus($"Se detuvo el envío de video: {exception.Message}");
        }
        catch (OpenCVException exception)
        {
            SetVideoStatus($"No se pudo capturar video: {exception.Message}");
        }
    }

    private async Task CaptureAudioSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CaptureAudioAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException exception)
        {
            SetAudioStatus($"Se detuvo el envío de audio: {exception.Message}");
        }
        catch (MmException exception)
        {
            SetAudioStatus($"No se pudo capturar audio: {exception.Message}");
        }
    }

    private async Task SendSilenceForRetryAsync(byte[] silence, CancellationToken cancellationToken)
    {
        for (var index = 0; index < 100 && !cancellationToken.IsCancellationRequested; index++)
        {
            PublishAudioLevel(0);
            if (session is not null)
            {
                await SendFrameAsync(AudioFrameType, silence, cancellationToken);
            }
            await Task.Delay(AudioBufferMilliseconds, cancellationToken);
        }
    }

    private async Task SendFrameAsync(byte frameType, byte[] payload, CancellationToken cancellationToken)
    {
        if (session is null)
        {
            return;
        }

        var timestampMicroseconds = (long)(clock.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
        await session.SendMediaFrameAsync(frameType, timestampMicroseconds, payload, cancellationToken);
    }

    private void PublishAudioLevel(float level)
    {
        if (audioMeterClock.ElapsedMilliseconds < 50)
        {
            return;
        }

        audioMeterClock.Restart();
        AudioLevelChanged?.Invoke(level);
    }

    private static float MeasureAudioLevel(byte[] samples)
    {
        var sampleCount = samples.Length / sizeof(short);
        if (sampleCount == 0)
        {
            return 0;
        }

        double sumSquares = 0;
        for (var offset = 0; offset < sampleCount * sizeof(short); offset += sizeof(short))
        {
            var sample = BitConverter.ToInt16(samples, offset) / 32768.0;
            sumSquares += sample * sample;
        }

        var rootMeanSquare = Math.Sqrt(sumSquares / sampleCount);
        return (float)Math.Clamp(rootMeanSquare * 8, 0, 1);
    }

    private void SetVideoStatus(string value)
    {
        lock (statusLock)
        {
            if (!string.IsNullOrWhiteSpace(windowsCaptureError))
            {
                value = $"{value} Captura nativa: {windowsCaptureError}";
            }
            if (!string.IsNullOrWhiteSpace(directShowCaptureError))
            {
                value = $"{value} DirectShow por nombre: {directShowCaptureError}";
            }
            videoStatus = value;
            PublishCombinedStatusLocked();
        }
    }

    private void RecordCaptureMetrics(string backend, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (!captureMetricsClock.IsRunning ||
            captureMetricsBackend != backend ||
            captureMetricsWidth != width ||
            captureMetricsHeight != height)
        {
            captureMetricsBackend = backend;
            captureMetricsWidth = width;
            captureMetricsHeight = height;
            captureMetricsFrameCount = 0;
            captureMetricsClock.Restart();
            CaptureMetricsChanged?.Invoke($"{width} × {height} · midiendo FPS · {backend}");
        }

        captureMetricsFrameCount++;
        var elapsed = captureMetricsClock.Elapsed;
        if (elapsed < TimeSpan.FromSeconds(1))
        {
            return;
        }

        var framesPerSecond = captureMetricsFrameCount / elapsed.TotalSeconds;
        CaptureMetricsChanged?.Invoke(
            $"{width} × {height} · {framesPerSecond:0.0} fps · {backend}");
        captureMetricsFrameCount = 0;
        captureMetricsClock.Restart();
    }

    private void SetAudioStatus(string value)
    {
        lock (statusLock)
        {
            audioStatus = value;
            PublishCombinedStatusLocked();
        }
    }

    private void PublishMediaDiagnostics(int? queuedAudioBlocks = null)
    {
        if (queuedAudioBlocks is int queueDepth)
        {
            Volatile.Write(ref audioQueueDepth, queueDepth);
        }
        if (audioDiagnosticsClock.Elapsed < TimeSpan.FromSeconds(1))
        {
            return;
        }

        audioDiagnosticsClock.Restart();
        var captured = Interlocked.Read(ref audioCapturedBlocks);
        var sent = Interlocked.Read(ref audioSentBlocks);
        var dropped = Interlocked.Read(ref audioDroppedBlocks);
        var queueSamples = Interlocked.Read(ref audioQueueDelaySamples);
        var averageQueueDelayMs = queueSamples == 0
            ? 0
            : Interlocked.Read(ref audioQueueDelayTotalTicks) /
              (double)queueSamples / TimeSpan.TicksPerMillisecond;
        var maxQueueDelayMs = Interlocked.Read(ref audioMaxQueueDelayTicks) /
                              (double)TimeSpan.TicksPerMillisecond;
        var lastLockWaitMs = session?.LastAudioWriteLockWait.TotalMilliseconds ?? 0;
        var maxLockWaitMs = session?.MaxAudioWriteLockWait.TotalMilliseconds ?? 0;
        var currentAudioQueueDepth = Volatile.Read(ref audioQueueDepth);
        var pendingVideoBytes = Interlocked.Read(ref queuedVideoBytes) +
                                (session?.PendingVideoBytes ?? 0);
        var videoSent = Interlocked.Read(ref videoSentFrames);
        var videoDropped = Interlocked.Read(ref videoDroppedFrames);
        var lastVideoQueueDelayMs = Interlocked.Read(ref lastVideoQueueDelayTicks) /
                                    (double)TimeSpan.TicksPerMillisecond;
        var maxVideoQueueDelayMs = Interlocked.Read(ref maxVideoQueueDelayTicks) /
                                   (double)TimeSpan.TicksPerMillisecond;
        var lastVideoSendMs = Interlocked.Read(ref lastVideoSendDurationTicks) /
                              (double)TimeSpan.TicksPerMillisecond;
        var maxVideoSendMs = Interlocked.Read(ref maxVideoSendDurationTicks) /
                             (double)TimeSpan.TicksPerMillisecond;
        var lastVideoIntervalMs = Interlocked.Read(ref lastVideoSendIntervalTicks) /
                                  (double)TimeSpan.TicksPerMillisecond;
        var maxVideoIntervalMs = Interlocked.Read(ref maxVideoSendIntervalTicks) /
                                 (double)TimeSpan.TicksPerMillisecond;

        lock (statusLock)
        {
            audioDiagnosticsStatus =
                $"Audio: {WrapDiagnosticCounter(captured)} capturados / " +
                $"{WrapDiagnosticCounter(sent)} enviados / " +
                $"{WrapDiagnosticCounter(dropped)} descartados; " +
                $"cola {currentAudioQueueDepth}/{AudioChunkCapacity}, demora {averageQueueDelayMs:0.0}/" +
                $"{maxQueueDelayMs:0.0} ms media/máx.; espera lock {lastLockWaitMs:0.0}/" +
                $"{maxLockWaitMs:0.0} ms últ./máx.; video " +
                $"{WrapDiagnosticCounter(videoSent)} enviados / " +
                $"{WrapDiagnosticCounter(videoDropped)} reemplazados ({currentVideoEncodingStatus}); " +
                $"pendiente {pendingVideoBytes:N0} B; " +
                $"cola {lastVideoQueueDelayMs:0.0}/{maxVideoQueueDelayMs:0.0} ms; " +
                $"envío {lastVideoSendMs:0.0}/{maxVideoSendMs:0.0} ms; " +
                $"intervalo {lastVideoIntervalMs:0.0}/{maxVideoIntervalMs:0.0} ms últ./máx.";
            PublishCombinedStatusLocked();
        }
    }

    private static long WrapDiagnosticCounter(long value) => value % DiagnosticCounterCycle;

    private void RecordAudioQueueDelay(TimeSpan delay)
    {
        Interlocked.Add(ref audioQueueDelayTotalTicks, delay.Ticks);
        Interlocked.Increment(ref audioQueueDelaySamples);

        var delayTicks = delay.Ticks;
        UpdateMaximum(ref audioMaxQueueDelayTicks, delayTicks);
    }

    private void QueueVideoFrame(byte[] payload)
    {
        if (session is null)
        {
            return;
        }

        var timestampMicroseconds = (long)(
            clock.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
        var frame = new CapturedVideoFrame(payload, timestampMicroseconds, Stopwatch.GetTimestamp());
        Interlocked.Add(ref queuedVideoBytes, payload.Length);
        if (!outgoingVideoFrames.Writer.TryWrite(frame))
        {
            Interlocked.Add(ref queuedVideoBytes, -payload.Length);
            Interlocked.Increment(ref videoDroppedFrames);
        }
        PublishMediaDiagnostics();
    }

    private async Task SendVideoFramesSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (videoEncoding is VideoEncoding.H264Nvenc or VideoEncoding.Av1Nvenc)
            {
                try
                {
                    await SendNvencVideoFramesAsync(videoEncoding, cancellationToken);
                }
                catch (Exception exception) when (
                    exception is IOException or InvalidDataException or
                        InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    currentVideoEncodingStatus = "JPEG (fallback)";
                    var codecName = videoEncoding == VideoEncoding.H264Nvenc
                        ? "H.264 NVENC"
                        : "AV1 NVENC";
                    SetVideoStatus(
                        $"No se pudo usar {codecName}; se continúa con JPEG. {exception.Message}");
                    await SendJpegVideoFramesAsync(cancellationToken);
                }
            }
            else
            {
                await SendJpegVideoFramesAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException exception)
        {
            SetVideoStatus($"Se detuvo el envío de video: {exception.Message}");
        }
    }

    private async Task SendJpegVideoFramesAsync(CancellationToken cancellationToken)
    {
        while (await outgoingVideoFrames.Reader.WaitToReadAsync(cancellationToken))
        {
            while (outgoingVideoFrames.Reader.TryRead(out var frame))
            {
                Interlocked.Add(ref queuedVideoBytes, -frame.Payload.Length);
                await SendEncodedVideoFrameAsync(
                    VideoFrameType,
                    frame.Payload,
                    frame.TimestampMicroseconds,
                    frame.CapturedTimestamp,
                    cancellationToken);
            }
        }
    }

    private async Task SendNvencVideoFramesAsync(
        VideoEncoding encoding,
        CancellationToken cancellationToken)
    {
        var frameType = encoding == VideoEncoding.H264Nvenc
            ? H264VideoFrameType
            : Av1VideoFrameType;
        using var encoder = new FfmpegNvencEncoder(
            encoding,
            videoFrameWidth,
            videoFrameHeight,
            VideoFrameRate);
        await encoder.RunAsync(
            outgoingVideoFrames.Reader,
            frame => Interlocked.Add(ref queuedVideoBytes, -frame.Payload.Length),
            async (frame, token) => await SendEncodedVideoFrameAsync(
                frameType,
                frame.Payload,
                frame.TimestampMicroseconds,
                frame.CapturedTimestamp,
                token),
            cancellationToken);
    }

    private async Task SendEncodedVideoFrameAsync(
        byte frameType,
        byte[] payload,
        long timestampMicroseconds,
        long capturedTimestamp,
        CancellationToken cancellationToken)
    {
        var queueDelay = Stopwatch.GetElapsedTime(capturedTimestamp);
        Interlocked.Exchange(ref lastVideoQueueDelayTicks, queueDelay.Ticks);
        UpdateMaximum(ref maxVideoQueueDelayTicks, queueDelay.Ticks);

        var sendStarted = Stopwatch.GetTimestamp();
        await session!.SendMediaFrameAsync(
            frameType,
            timestampMicroseconds,
            payload,
            cancellationToken);
        var sendDuration = Stopwatch.GetElapsedTime(sendStarted);
        Interlocked.Exchange(ref lastVideoSendDurationTicks, sendDuration.Ticks);
        UpdateMaximum(ref maxVideoSendDurationTicks, sendDuration.Ticks);
        Interlocked.Increment(ref videoSentFrames);

        var completedTimestamp = Stopwatch.GetTimestamp();
        var previousCompletedTimestamp = Interlocked.Exchange(
            ref lastVideoSendCompletedTimestamp,
            completedTimestamp);
        if (previousCompletedTimestamp != 0)
        {
            var sendInterval = Stopwatch.GetElapsedTime(
                previousCompletedTimestamp,
                completedTimestamp);
            Interlocked.Exchange(ref lastVideoSendIntervalTicks, sendInterval.Ticks);
            UpdateMaximum(ref maxVideoSendIntervalTicks, sendInterval.Ticks);
        }
        PublishMediaDiagnostics();
    }

    private static void UpdateMaximum(ref long maximum, long value)
    {
        var currentMaximum = Interlocked.Read(ref maximum);
        while (value > currentMaximum)
        {
            var previousMaximum = Interlocked.CompareExchange(
                ref maximum,
                value,
                currentMaximum);
            if (previousMaximum == currentMaximum)
            {
                break;
            }
            currentMaximum = previousMaximum;
        }
    }

    private void PublishCombinedStatusLocked()
    {
        var status = $"{videoStatus} {audioStatus}";
        if (!string.IsNullOrWhiteSpace(audioDiagnosticsStatus))
        {
            status = $"{status} {audioDiagnosticsStatus}";
        }
        StatusChanged?.Invoke(status);
    }

    private sealed class SharedWasapiCapture : WasapiCapture
    {
        public SharedWasapiCapture(MMDevice captureDevice, bool useEventSync, int audioBufferMillisecondsLength)
            : base(captureDevice, useEventSync, audioBufferMillisecondsLength)
        {
        }

        protected override AudioClientStreamFlags GetAudioClientStreamFlags()
        {
            return base.GetAudioClientStreamFlags() |
                   AudioClientStreamFlags.AutoConvertPcm |
                   AudioClientStreamFlags.SrcDefaultQuality;
        }
    }

    private static byte[] CreateFallbackFrame(int width, int height)
    {
        using var image = new Mat(
            new OpenCvSharp.Size(width, height),
            MatType.CV_8UC3,
            new Scalar(48, 48, 48));
        Cv2.PutText(
            image,
            "Sin señal de cámara",
            new OpenCvSharp.Point(705, 550),
            HersheyFonts.HersheySimplex,
            1.0,
            new Scalar(230, 230, 230),
            2);
        if (!Cv2.ImEncode(".jpg", image, out var jpegFrame))
        {
            throw new InvalidOperationException("No se pudo crear la imagen genérica de cámara.");
        }
        return jpegFrame;
    }
}
