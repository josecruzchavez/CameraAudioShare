using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShareCameraAudioSender;

internal sealed class PairingClient : IDisposable
{
    private const int MaximumHandshakeLineLength = 4096;
    private const int CameraControlBodyLength = 34;
    private const byte VideoFrameType = 1;
    private const byte AudioFrameType = 2;
    private const byte WindowsPreviewStateFrameType = 3;
    private static readonly byte[] ServerHelloLabel = Encoding.UTF8.GetBytes(
        "GDW-ShareCameraAudio server hello v2\n");
    private static readonly byte[] TranscriptLabel = Encoding.UTF8.GetBytes(
        "GDW-ShareCameraAudio handshake v2\n");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TcpClient client;
    private readonly NetworkStream stream;
    private readonly byte[] sessionKey;
    private readonly CancellationTokenSource disconnectMonitoring = new();
    private readonly SemaphoreSlim streamWriteLock = new(1, 1);
    private readonly object audioWritePriorityLock = new();
    private readonly Stopwatch sessionClock = Stopwatch.StartNew();
    private TaskCompletionSource<bool> audioWritersDrained = CreateCompletedSignal();
    private int disconnectReported;
    private int pendingAudioWriters;
    private int remotePreviewEnabled;
    private long nextSequence;
    private long pendingVideoBytes;
    private long lastAudioWriteLockWaitTicks;
    private long maxAudioWriteLockWaitTicks;
    private ulong lastCameraControlSequence;

    private PairingClient(
        TcpClient client,
        byte[] sessionKey,
        byte[] receiverPublicKey,
        ReceiverConnectionCandidate selectedCandidate)
    {
        this.client = client;
        stream = client.GetStream();
        this.sessionKey = sessionKey;
        ReceiverPublicKey = receiverPublicKey;
        ReceiverFingerprint = Convert.ToHexString(SHA256.HashData(receiverPublicKey)[..8]);
        SelectedReceiver = selectedCandidate.Endpoint;
        LocalInterface = selectedCandidate.LocalInterface;
        LocalAddress = ((IPEndPoint)client.Client.LocalEndPoint!).Address;
        _ = MonitorDisconnectAsync();
        _ = ReceiveMacControlAsync();
    }

    public byte[] ReceiverPublicKey { get; }
    public string ReceiverFingerprint { get; }
    public ReceiverEndpoint SelectedReceiver { get; }
    public LocalInterfaceAddress LocalInterface { get; }
    public IPAddress LocalAddress { get; }
    public event Action? Disconnected;
    public event Action<bool>? CameraPreviewChanged;
    public bool IsDisconnected => Volatile.Read(ref disconnectReported) != 0;
    public bool RemotePreviewEnabled => Volatile.Read(ref remotePreviewEnabled) != 0;
    public long PendingVideoBytes => Interlocked.Read(ref pendingVideoBytes);
    public TimeSpan LastAudioWriteLockWait =>
        TimeSpan.FromTicks(Interlocked.Read(ref lastAudioWriteLockWaitTicks));
    public TimeSpan MaxAudioWriteLockWait =>
        TimeSpan.FromTicks(Interlocked.Read(ref maxAudioWriteLockWaitTicks));

    public async Task SendMediaFrameAsync(
        byte mediaType,
        long timestampMicroseconds,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        var isAudio = mediaType == AudioFrameType;
        var isVideo = mediaType == VideoFrameType;
        if (isAudio)
        {
            RegisterAudioWriter();
        }
        if (isVideo)
        {
            Interlocked.Add(ref pendingVideoBytes, payload.Length);
        }

        var lockWaitStarted = Stopwatch.GetTimestamp();
        var lockAcquired = false;
        try
        {
            if (isVideo)
            {
                await WaitForAudioWritersAsync(cancellationToken);
            }
            await streamWriteLock.WaitAsync(cancellationToken);
            lockAcquired = true;
            if (isAudio)
            {
                RecordAudioWriteLockWait(Stopwatch.GetElapsedTime(lockWaitStarted));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var encryptedLength = payload.Length;
            var bodyLength = 17 + encryptedLength + 16;
            if (bodyLength > 8 * 1024 * 1024)
            {
                throw new InvalidDataException("El cuadro de medios excede el tamaño permitido.");
            }

            var sequence = Interlocked.Increment(ref nextSequence);
            var packet = new byte[4 + bodyLength];
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0, 4), (uint)bodyLength);
            packet[4] = mediaType;
            BinaryPrimitives.WriteUInt64BigEndian(packet.AsSpan(5, 8), (ulong)sequence);
            BinaryPrimitives.WriteInt64BigEndian(packet.AsSpan(13, 8), timestampMicroseconds);

            var nonce = new byte[12];
            "WIN1"u8.CopyTo(nonce);
            BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), (ulong)sequence);
            var associatedData = packet.AsSpan(4, 17).ToArray();
            using (var aes = new AesGcm(sessionKey, 16))
            {
                aes.Encrypt(
                    nonce,
                    payload,
                    packet.AsSpan(21, encryptedLength),
                    packet.AsSpan(21 + encryptedLength, 16),
                    associatedData);
            }

            await stream.WriteAsync(packet, CancellationToken.None);
        }
        finally
        {
            if (lockAcquired)
            {
                streamWriteLock.Release();
            }
            if (isAudio)
            {
                UnregisterAudioWriter();
            }
            if (isVideo)
            {
                Interlocked.Add(ref pendingVideoBytes, -payload.Length);
            }
        }
    }

    private void RegisterAudioWriter()
    {
        lock (audioWritePriorityLock)
        {
            if (pendingAudioWriters == 0)
            {
                audioWritersDrained = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
            pendingAudioWriters++;
        }
    }

    private void UnregisterAudioWriter()
    {
        lock (audioWritePriorityLock)
        {
            pendingAudioWriters--;
            if (pendingAudioWriters == 0)
            {
                audioWritersDrained.TrySetResult(true);
            }
        }
    }

    private async Task WaitForAudioWritersAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task waitTask;
            lock (audioWritePriorityLock)
            {
                if (pendingAudioWriters == 0)
                {
                    return;
                }
                waitTask = audioWritersDrained.Task;
            }
            await waitTask.WaitAsync(cancellationToken);
        }
    }

    private void RecordAudioWriteLockWait(TimeSpan wait)
    {
        Interlocked.Exchange(ref lastAudioWriteLockWaitTicks, wait.Ticks);

        var waitTicks = wait.Ticks;
        var maxWaitTicks = Interlocked.Read(ref maxAudioWriteLockWaitTicks);
        while (waitTicks > maxWaitTicks)
        {
            var previousMax = Interlocked.CompareExchange(
                ref maxAudioWriteLockWaitTicks,
                waitTicks,
                maxWaitTicks);
            if (previousMax == maxWaitTicks)
            {
                break;
            }
            maxWaitTicks = previousMax;
        }
    }

    private static TaskCompletionSource<bool> CreateCompletedSignal()
    {
        var signal = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult(true);
        return signal;
    }

    public Task SendWindowsPreviewStateAsync(bool enabled, CancellationToken cancellationToken)
    {
        var timestampMicroseconds = (long)(
            sessionClock.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
        var payload = new[] { enabled ? (byte)1 : (byte)0 };
        return SendMediaFrameAsync(
            WindowsPreviewStateFrameType,
            timestampMicroseconds,
            payload,
            cancellationToken);
    }

    public static async Task<PairingClient> ConnectAsync(
        IReadOnlyList<ReceiverConnectionCandidate> candidates,
        DeviceIdentity identity,
        string? trustedReceiverPublicKey,
        Func<string, string, bool, Task<bool>> approveReceiver,
        CancellationToken cancellationToken)
    {
        TcpClient? client = null;
        ReceiverConnectionCandidate? selectedCandidate = null;
        byte[]? sessionKey = null;
        try
        {
            var connectionFailures = new List<string>();
            foreach (var candidate in candidates)
            {
                var candidateClient = new TcpClient(candidate.Endpoint.Address.AddressFamily);
                try
                {
                    candidateClient.Client.Bind(new IPEndPoint(candidate.LocalInterface.Address, 0));
                    using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);
                    attemptCancellation.CancelAfter(TimeSpan.FromSeconds(3));
                    await candidateClient.ConnectAsync(
                        candidate.Endpoint.Address,
                        candidate.Endpoint.Port,
                        attemptCancellation.Token);
                    client = candidateClient;
                    selectedCandidate = candidate;
                    break;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    candidateClient.Dispose();
                    connectionFailures.Add(
                        $"{candidate.LocalInterface.InterfaceType} «{candidate.LocalInterface.InterfaceName}» " +
                        $"({candidate.LocalInterface.Address}) " +
                        $"-> {candidate.Endpoint.Address}: tiempo de conexión agotado.");
                }
                catch (Exception exception) when (exception is SocketException or ArgumentException)
                {
                    candidateClient.Dispose();
                    connectionFailures.Add(
                        $"{candidate.LocalInterface.InterfaceType} «{candidate.LocalInterface.InterfaceName}» " +
                        $"({candidate.LocalInterface.Address}) " +
                        $"-> {candidate.Endpoint.Address}: {exception.Message}");
                }
                catch (OperationCanceledException)
                {
                    candidateClient.Dispose();
                    throw;
                }
            }

            if (client is null || selectedCandidate is null)
            {
                var details = connectionFailures.Count == 0
                    ? "No hay rutas de red disponibles."
                    : string.Join(" | ", connectionFailures);
                throw new IOException($"No se pudo conectar con la Mac por Ethernet ni por Wi-Fi. {details}");
            }

            var endpoint = selectedCandidate.Endpoint;
            var stream = client.GetStream();
            var serverHello = await ReadMessageAsync<ServerHelloMessage>(stream, cancellationToken);
            if (serverHello.Type != "hello" || serverHello.Version != 2)
            {
                throw new InvalidDataException("La Mac respondió con una versión de protocolo no compatible.");
            }

            var serverNonce = DecodeBase64(serverHello.Nonce, 32, "nonce del receptor");
            var serverPublicKey = DecodeBase64(serverHello.PublicKey, 65, "clave efímera del receptor");
            var receiverIdentity = DecodeBase64(serverHello.IdentityPublicKey, 65, "identidad del receptor");
            var serverSignature = DecodeBase64Range(serverHello.Signature, 8, 72, "firma del receptor");
            if (serverPublicKey[0] != 0x04 || receiverIdentity[0] != 0x04)
            {
                throw new InvalidDataException("La Mac envió una clave pública no válida.");
            }

            var signedServerHello = BuildServerHelloData(serverNonce, serverPublicKey, receiverIdentity);
            using (var receiverSigningKey = DeviceIdentity.ImportPublicKey(receiverIdentity))
            {
                if (!receiverSigningKey.VerifyData(
                        signedServerHello,
                        serverSignature,
                        HashAlgorithmName.SHA256,
                        DSASignatureFormat.Rfc3279DerSequence))
                {
                    throw new CryptographicException("La firma de identidad de la Mac no es válida.");
                }
            }

            var receiverFingerprint = Convert.ToHexString(SHA256.HashData(receiverIdentity)[..8]);
            var receiverIsTrusted = false;
            if (trustedReceiverPublicKey is not null)
            {
                var previousIdentity = Convert.FromBase64String(trustedReceiverPublicKey);
                receiverIsTrusted = CryptographicOperations.FixedTimeEquals(previousIdentity, receiverIdentity);
            }
            if (!receiverIsTrusted &&
                !await approveReceiver(endpoint.Name, receiverFingerprint, trustedReceiverPublicKey is not null))
            {
                throw new CryptographicException("No se aprobó la identidad de la Mac.");
            }

            var clientNonce = RandomNumberGenerator.GetBytes(32);
            using var localKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var localParameters = localKey.ExportParameters(includePrivateParameters: false);
            var clientPublicKey = new byte[65];
            clientPublicKey[0] = 0x04;
            localParameters.Q.X!.CopyTo(clientPublicKey, 1);
            localParameters.Q.Y!.CopyTo(clientPublicKey, 33);

            using var remoteKey = ECDiffieHellman.Create();
            remoteKey.ImportParameters(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = serverPublicKey[1..33],
                    Y = serverPublicKey[33..65]
                }
            });

            var clientName = Environment.MachineName;
            var transcript = BuildTranscript(
                serverNonce,
                clientNonce,
                serverPublicKey,
                clientPublicKey,
                receiverIdentity,
                identity.PublicKey,
                clientName);
            var signature = identity.Sign(WithLabel("client-hello", transcript));
            await WriteMessageAsync(
                stream,
                new ClientHelloMessage
                {
                    Type = "hello",
                    Version = 2,
                    Nonce = Convert.ToBase64String(clientNonce),
                    PublicKey = Convert.ToBase64String(clientPublicKey),
                    IdentityPublicKey = Convert.ToBase64String(identity.PublicKey),
                    DeviceName = clientName,
                    Signature = Convert.ToBase64String(signature)
                },
                cancellationToken);

            var sharedSecret = localKey.DeriveRawSecretAgreement(remoteKey.PublicKey);
            try
            {
                sessionKey = HKDF.DeriveKey(
                    HashAlgorithmName.SHA256,
                    sharedSecret,
                    32,
                    [.. serverNonce, .. clientNonce],
                    transcript);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sharedSecret);
            }

            var serverFinished = await ReadMessageAsync<FinishMessage>(stream, cancellationToken);
            VerifyFinish(
                serverFinished,
                "serverFinished",
                "server-finished",
                receiverIdentity,
                transcript);

            await WriteMessageAsync(
                stream,
                new FinishMessage
                {
                    Type = "clientFinished",
                    Signature = Convert.ToBase64String(identity.Sign(WithLabel("client-finished", transcript)))
                },
                cancellationToken);

            var pairedClient = new PairingClient(
                client,
                sessionKey,
                receiverIdentity,
                selectedCandidate);
            sessionKey = null;
            return pairedClient;
        }
        catch
        {
            client?.Dispose();
            if (sessionKey is not null)
            {
                CryptographicOperations.ZeroMemory(sessionKey);
            }
            throw;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref disconnectReported, 1);
        disconnectMonitoring.Cancel();
        client.Dispose();
        CryptographicOperations.ZeroMemory(sessionKey);
        CryptographicOperations.ZeroMemory(ReceiverPublicKey);
        disconnectMonitoring.Dispose();
    }

    private static void VerifyFinish(
        FinishMessage message,
        string expectedType,
        string label,
        byte[] identityPublicKey,
        byte[] transcript)
    {
        if (message.Type != expectedType)
        {
            throw new InvalidDataException("La respuesta de autenticación de la Mac no es válida.");
        }

        var signature = DecodeBase64Range(message.Signature, 8, 72, "firma de autenticación");
        using var key = DeviceIdentity.ImportPublicKey(identityPublicKey);
        if (!key.VerifyData(
                WithLabel(label, transcript),
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence))
        {
            throw new CryptographicException("La firma de autenticación de la Mac no coincide.");
        }
    }

    private static byte[] BuildServerHelloData(
        byte[] serverNonce,
        byte[] serverPublicKey,
        byte[] receiverIdentity)
    {
        var data = new byte[ServerHelloLabel.Length + serverNonce.Length + serverPublicKey.Length + receiverIdentity.Length];
        var offset = 0;
        Append(ServerHelloLabel);
        Append(serverNonce);
        Append(serverPublicKey);
        Append(receiverIdentity);
        return data;

        void Append(byte[] value)
        {
            value.CopyTo(data, offset);
            offset += value.Length;
        }
    }

    private static byte[] BuildTranscript(
        byte[] serverNonce,
        byte[] clientNonce,
        byte[] serverPublicKey,
        byte[] clientPublicKey,
        byte[] serverIdentity,
        byte[] clientIdentity,
        string clientName)
    {
        var name = Encoding.UTF8.GetBytes(clientName);
        var data = new byte[
            TranscriptLabel.Length +
            serverNonce.Length +
            clientNonce.Length +
            serverPublicKey.Length +
            clientPublicKey.Length +
            serverIdentity.Length +
            clientIdentity.Length +
            name.Length];
        var offset = 0;
        Append(TranscriptLabel);
        Append(serverNonce);
        Append(clientNonce);
        Append(serverPublicKey);
        Append(clientPublicKey);
        Append(serverIdentity);
        Append(clientIdentity);
        Append(name);
        return data;

        void Append(byte[] value)
        {
            value.CopyTo(data, offset);
            offset += value.Length;
        }
    }

    private static byte[] WithLabel(string label, byte[] transcript)
    {
        var labelBytes = Encoding.UTF8.GetBytes(label);
        var message = new byte[transcript.Length + labelBytes.Length];
        transcript.CopyTo(message, 0);
        labelBytes.CopyTo(message, transcript.Length);
        return message;
    }

    private static byte[] DecodeBase64(string value, int expectedLength, string fieldName)
    {
        try
        {
            var decoded = Convert.FromBase64String(value);
            if (decoded.Length == expectedLength)
            {
                return decoded;
            }
        }
        catch (FormatException)
        {
        }

        throw new InvalidDataException($"El campo {fieldName} recibido no es válido.");
    }

    private static byte[] DecodeBase64Range(string value, int minimumLength, int maximumLength, string fieldName)
    {
        try
        {
            var decoded = Convert.FromBase64String(value);
            if (decoded.Length >= minimumLength && decoded.Length <= maximumLength)
            {
                return decoded;
            }
        }
        catch (FormatException)
        {
        }

        throw new InvalidDataException($"El campo {fieldName} recibido no es válido.");
    }

    private async Task MonitorDisconnectAsync()
    {
        try
        {
            while (!disconnectMonitoring.IsCancellationRequested)
            {
                if (client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0)
                {
                    OnDisconnected();
                    return;
                }

                await Task.Delay(500, disconnectMonitoring.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
            OnDisconnected();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ReceiveMacControlAsync()
    {
        var lengthBuffer = new byte[sizeof(uint)];
        try
        {
            while (!disconnectMonitoring.IsCancellationRequested)
            {
                await ReadExactlyAsync(lengthBuffer, disconnectMonitoring.Token);
                var bodyLength = BinaryPrimitives.ReadUInt32BigEndian(lengthBuffer);
                if (bodyLength != CameraControlBodyLength)
                {
                    throw new InvalidDataException("La Mac envió un control con tamaño no válido.");
                }

                var frame = new byte[CameraControlBodyLength];
                await ReadExactlyAsync(frame, disconnectMonitoring.Token);
                ProcessMacControlFrame(frame);
            }
        }
        catch (OperationCanceledException) when (disconnectMonitoring.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is EndOfStreamException or IOException or SocketException
                or CryptographicException or InvalidDataException or ObjectDisposedException)
        {
            OnDisconnected();
        }
    }

    private async Task ReadExactlyAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var bytesRead = await stream.ReadAsync(buffer[offset..], cancellationToken);
            if (bytesRead == 0)
            {
                throw new EndOfStreamException("La Mac cerró la conexión de control.");
            }
            offset += bytesRead;
        }
    }

    private void ProcessMacControlFrame(byte[] frame)
    {
        if (frame.Length != CameraControlBodyLength || (frame[0] != 3 && frame[0] != 4) ||
            lastCameraControlSequence == ulong.MaxValue)
        {
            throw new InvalidDataException("La Mac envió un control no válido.");
        }

        var sequence = BinaryPrimitives.ReadUInt64BigEndian(frame.AsSpan(1, sizeof(ulong)));
        if (sequence != lastCameraControlSequence + 1)
        {
            throw new InvalidDataException("La secuencia del control no es válida.");
        }

        Span<byte> nonce = stackalloc byte[12];
        "MAC1"u8.CopyTo(nonce);
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], sequence);
        Span<byte> plaintext = stackalloc byte[1];
        using (var aes = new AesGcm(sessionKey, 16))
        {
            aes.Decrypt(
                nonce,
                frame.AsSpan(17, 1),
                frame.AsSpan(18, 16),
                plaintext,
                frame.AsSpan(0, 17));
        }

        if (plaintext[0] > 1)
        {
            throw new InvalidDataException("El estado recibido no es válido.");
        }

        lastCameraControlSequence = sequence;
        var enabled = plaintext[0] == 1;
        if (frame[0] == 3)
        {
            // Accept legacy Meet camera-use controls, but let preview alone control capture.
            return;
        }

        if (Interlocked.Exchange(ref remotePreviewEnabled, enabled ? 1 : 0) !=
            (enabled ? 1 : 0))
        {
            CameraPreviewChanged?.Invoke(enabled);
        }
    }

    private void OnDisconnected()
    {
        if (Interlocked.Exchange(ref disconnectReported, 1) == 0)
        {
            Disconnected?.Invoke();
        }
    }

    private static async Task WriteMessageAsync<T>(
        NetworkStream stream,
        T message,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (json.Length > MaximumHandshakeLineLength)
        {
            throw new InvalidDataException("El mensaje de emparejamiento excede el límite permitido.");
        }

        var frame = ArrayPool<byte>.Shared.Rent(json.Length + 1);
        try
        {
            json.CopyTo(frame, 0);
            frame[json.Length] = (byte)'\n';
            await stream.WriteAsync(frame.AsMemory(0, json.Length + 1), cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame, clearArray: true);
        }
    }

    private static async Task<T> ReadMessageAsync<T>(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var line = new List<byte>();
        var buffer = new byte[512];
        while (line.Count <= MaximumHandshakeLineLength)
        {
            var bytesRead = await stream.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
            {
                throw new EndOfStreamException("La Mac cerró la conexión durante el emparejamiento.");
            }

            for (var index = 0; index < bytesRead; index++)
            {
                if (buffer[index] == (byte)'\n')
                {
                    if (index != bytesRead - 1)
                    {
                        throw new InvalidDataException("Se recibió más de un mensaje en una trama.");
                    }

                    return JsonSerializer.Deserialize<T>(line.ToArray(), JsonOptions)
                        ?? throw new InvalidDataException("La Mac envió un mensaje de emparejamiento vacío.");
                }

                line.Add(buffer[index]);
                if (line.Count > MaximumHandshakeLineLength)
                {
                    throw new InvalidDataException("El mensaje de emparejamiento excede el límite permitido.");
                }
            }
        }

        throw new InvalidDataException("El mensaje de emparejamiento excede el límite permitido.");
    }

    private sealed class ServerHelloMessage
    {
        public string Type { get; init; } = "";
        public int Version { get; init; }
        public string Nonce { get; init; } = "";
        public string PublicKey { get; init; } = "";
        public string IdentityPublicKey { get; init; } = "";
        public string Signature { get; init; } = "";
    }

    private sealed class ClientHelloMessage
    {
        public string Type { get; init; } = "";
        public int Version { get; init; }
        public string Nonce { get; init; } = "";
        public string PublicKey { get; init; } = "";
        public string IdentityPublicKey { get; init; } = "";
        public string DeviceName { get; init; } = "";
        public string Signature { get; init; } = "";
    }

    private sealed class FinishMessage
    {
        public string Type { get; init; } = "";
        public string Signature { get; init; } = "";
    }
}
