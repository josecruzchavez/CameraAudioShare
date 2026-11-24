using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using NAudio;
using NAudio.Wave;
using OpenCvSharp;

namespace ShareCameraAudioSender;

internal sealed class MediaCaptureService : IDisposable
{
    private static readonly VideoCaptureAPIs[] CameraCaptureBackends =
    [
        VideoCaptureAPIs.DSHOW,
        VideoCaptureAPIs.MSMF
    ];
    private const byte VideoFrameType = 1;
    private const byte AudioFrameType = 2;
    private const int AudioSampleRate = 48_000;
    private const int AudioChannels = 1;
    private const int AudioBitsPerSample = 16;
    private const int AudioBufferMilliseconds = 20;
    private readonly PairingClient session;
    private readonly int? cameraIndex;
    private readonly int? microphoneIndex;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly object statusLock = new();
    private readonly byte[] fallbackFrame;
    private readonly HashSet<VideoCaptureAPIs> blackCameraBackends = new();
    private string videoStatus = "Preparando video.";
    private string audioStatus = "Preparando audio.";
    private int cameraBackendIndex;

    public MediaCaptureService(PairingClient session, int? cameraIndex, int? microphoneIndex)
    {
        this.session = session;
        this.cameraIndex = cameraIndex;
        this.microphoneIndex = microphoneIndex;
        fallbackFrame = CreateFallbackFrame();
    }

    public event Action<string>? StatusChanged;

    public void Start()
    {
        _ = Task.Run(() => CaptureVideoSafelyAsync(cancellation.Token));
        _ = Task.Run(() => CaptureAudioSafelyAsync(cancellation.Token));
    }

    public void Dispose()
    {
        cancellation.Cancel();
        cancellation.Dispose();
    }

    private async Task CaptureVideoAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (cameraIndex is null)
            {
                SetVideoStatus("No hay cámara seleccionada; enviando una imagen genérica.");
                await SendFallbackFramesAsync(fallbackFrame, cancellationToken);
                continue;
            }

            var fallbackRequired = false;
            var backend = CameraCaptureBackends[cameraBackendIndex];
            try
            {
                using var capture = new VideoCapture(cameraIndex.Value, backend);
                if (!capture.IsOpened())
                {
                    SetVideoStatus($"No se pudo abrir la cámara con {backend}; probando otro backend.");
                    AdvanceCameraBackend();
                    fallbackRequired = true;
                }
                else
                {
                    SetVideoStatus($"Capturando y enviando video mediante {backend}.");

                    using var frame = new Mat();
                    using var resized = new Mat();
                    var consecutiveBlackFrames = 0;
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        if (!capture.Read(frame) || frame.Empty())
                        {
                            SetVideoStatus($"La cámara no entrega cuadros con {backend}; probando otro backend.");
                            AdvanceCameraBackend();
                            fallbackRequired = true;
                            break;
                        }

                        Cv2.Resize(frame, resized, new OpenCvSharp.Size(640, 360));
                        var averageColor = Cv2.Mean(resized);
                        if (averageColor.Val0 < 3 && averageColor.Val1 < 3 && averageColor.Val2 < 3)
                        {
                            consecutiveBlackFrames++;
                            if (consecutiveBlackFrames == 15)
                            {
                                blackCameraBackends.Add(backend);
                                SetVideoStatus(blackCameraBackends.Count == CameraCaptureBackends.Length
                                    ? "La cámara entrega cuadros negros con ambos backends. Revisa el obturador y los permisos de cámara de Windows."
                                    : $"La cámara entrega cuadros negros con {backend}; probando otro backend.");
                                AdvanceCameraBackend();
                                fallbackRequired = true;
                                break;
                            }
                        }
                        else
                        {
                            if (consecutiveBlackFrames > 0)
                            {
                                blackCameraBackends.Clear();
                                SetVideoStatus($"Capturando y enviando video mediante {backend}.");
                            }
                            consecutiveBlackFrames = 0;
                        }

                        if (Cv2.ImEncode(".jpg", resized, out var jpegFrame))
                        {
                            await SendFrameAsync(VideoFrameType, jpegFrame, cancellationToken);
                        }

                        await Task.Delay(66, cancellationToken);
                    }
                }
            }
            catch (OpenCVException exception)
            {
                SetVideoStatus($"Cámara no disponible; enviando una imagen genérica. {exception.Message}");
                AdvanceCameraBackend();
                fallbackRequired = true;
            }
            catch (IOException exception)
            {
                SetVideoStatus($"Se detuvo el envío de video: {exception.Message}");
                return;
            }

            if (fallbackRequired && !cancellationToken.IsCancellationRequested)
            {
                await SendFrameAsync(VideoFrameType, fallbackFrame, cancellationToken);
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }

    }

    private void AdvanceCameraBackend()
    {
        cameraBackendIndex = (cameraBackendIndex + 1) % CameraCaptureBackends.Length;
    }

    private async Task SendFallbackFramesAsync(byte[] fallbackFrame, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await SendFrameAsync(VideoFrameType, fallbackFrame, cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private async Task CaptureAudioAsync(CancellationToken cancellationToken)
    {
        var silence = new byte[AudioSampleRate * AudioChannels * (AudioBitsPerSample / 8) *
            AudioBufferMilliseconds / 1000];

        while (!cancellationToken.IsCancellationRequested)
        {
            if (microphoneIndex is null)
            {
                SetAudioStatus("No hay micrófono seleccionado; enviando silencio.");
                await SendSilenceForRetryAsync(silence, cancellationToken);
                continue;
            }

            var chunks = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
            var stopped = new TaskCompletionSource<Exception?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            WaveInEvent? input = null;
            var retryAfterSilence = false;
            try
            {
                input = new WaveInEvent
                {
                    DeviceNumber = microphoneIndex.Value,
                    WaveFormat = new WaveFormat(AudioSampleRate, AudioBitsPerSample, AudioChannels),
                    BufferMilliseconds = AudioBufferMilliseconds,
                    NumberOfBuffers = 3
                };
                input.DataAvailable += (_, args) =>
                {
                    if (args.BytesRecorded <= 0)
                    {
                        return;
                    }
                    var chunk = new byte[args.BytesRecorded];
                    Buffer.BlockCopy(args.Buffer, 0, chunk, 0, args.BytesRecorded);
                    chunks.Writer.TryWrite(chunk);
                };
                input.RecordingStopped += (_, args) => stopped.TrySetResult(args.Exception);
                input.StartRecording();
                SetAudioStatus("Capturando y enviando audio.");

                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(AudioBufferMilliseconds));
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    if (stopped.Task.IsCompleted)
                    {
                        var exception = await stopped.Task;
                        SetAudioStatus(exception is null
                            ? "Micrófono desconectado; enviando silencio."
                            : $"Micrófono desconectado; enviando silencio. {exception.Message}");
                        retryAfterSilence = true;
                        break;
                    }

                    var chunkToSend = silence;
                    while (chunks.Reader.TryRead(out var availableChunk))
                    {
                        chunkToSend = availableChunk;
                    }
                    await SendFrameAsync(AudioFrameType, chunkToSend, cancellationToken);
                }
            }
            catch (MmException exception)
            {
                SetAudioStatus($"Micrófono no disponible; enviando silencio. {exception.Message}");
                retryAfterSilence = true;
            }
            catch (IOException exception)
            {
                SetAudioStatus($"Se detuvo el envío de audio: {exception.Message}");
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            finally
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
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                if (retryAfterSilence)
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
            await SendFrameAsync(AudioFrameType, silence, cancellationToken);
            await Task.Delay(AudioBufferMilliseconds, cancellationToken);
        }
    }

    private async Task SendFrameAsync(byte frameType, byte[] payload, CancellationToken cancellationToken)
    {
        var timestampMicroseconds = (long)(clock.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
        await session.SendMediaFrameAsync(frameType, timestampMicroseconds, payload, cancellationToken);
    }

    private void SetVideoStatus(string value)
    {
        lock (statusLock)
        {
            videoStatus = value;
            StatusChanged?.Invoke($"{videoStatus} {audioStatus}");
        }
    }

    private void SetAudioStatus(string value)
    {
        lock (statusLock)
        {
            audioStatus = value;
            StatusChanged?.Invoke($"{videoStatus} {audioStatus}");
        }
    }

    private static byte[] CreateFallbackFrame()
    {
        using var image = new Mat(
            new OpenCvSharp.Size(640, 360),
            MatType.CV_8UC3,
            new Scalar(48, 48, 48));
        Cv2.PutText(
            image,
            "Camera unavailable",
            new OpenCvSharp.Point(105, 190),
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
