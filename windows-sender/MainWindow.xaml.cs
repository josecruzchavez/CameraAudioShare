using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using NAudio;
using NAudio.Wave;
using OpenCvSharp;

namespace ShareCameraAudioSender;

public partial class MainWindow : System.Windows.Window
{
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "GDW-ShareCameraAudio";
    private const string BackgroundArgument = "--background";
    private readonly string identityPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GDW",
        "ShareCameraAudio",
        "device-identity.bin");
    private readonly string settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GDW",
        "ShareCameraAudio",
        "settings.json");
    private SenderSettings settings = new();
    private string? settingsWarning;
    private bool updatingStartupCheckbox;
    private PairingClient? pairingClient;
    private MediaCaptureService? mediaCapture;
    private CancellationTokenSource? connectCancellation;
    private DeviceIdentity? deviceIdentity;
    private ReceiverDiscoveryService? discoveryService;
    private ReceiverEndpoint? lastReceiver;
    private bool connectionAttemptInProgress;
    private readonly HashSet<string> rejectedReceiverIdentities = new(StringComparer.Ordinal);
    private readonly HashSet<string> rejectedReceiverNames = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        LoadDevices();
        LoadStartupSetting();
        Closing += MainWindow_Closing;
        StartDiscovery();
    }

    private void LoadDevices()
    {
        var cameras = new List<CaptureDevice>();
        var microphones = new List<CaptureDevice>();
        var errors = new List<string>();
        IReadOnlyList<string> cameraNames = Array.Empty<string>();

        try
        {
            cameraNames = DirectShowCameraEnumerator.GetCameraNames();
        }
        catch (COMException exception)
        {
            errors.Add($"No se pudieron leer los nombres de las cámaras: {exception.Message}");
        }

        try
        {
            for (var index = 0; index < 10; index++)
            {
                using var capture = new VideoCapture(index, VideoCaptureAPIs.DSHOW);
                if (capture.IsOpened())
                {
                    var name = index < cameraNames.Count
                        ? cameraNames[index]
                        : $"Cámara {index + 1}";
                    cameras.Add(new CaptureDevice(index, name));
                }
            }
        }
        catch (OpenCVException exception)
        {
            errors.Add($"No se pudieron enumerar las cámaras: {exception.Message}");
        }

        try
        {
            for (var index = 0; index < WaveIn.DeviceCount; index++)
            {
                var capabilities = WaveIn.GetCapabilities(index);
                microphones.Add(new CaptureDevice(index, capabilities.ProductName));
            }
        }
        catch (MmException exception)
        {
            errors.Add($"No se pudieron enumerar los micrófonos: {exception.Message}");
        }

        CameraSelector.ItemsSource = cameras;
        MicrophoneSelector.ItemsSource = microphones;
        CameraSelector.SelectedItem = FindSavedDevice(cameras, settings.CameraIndex, settings.CameraName)
            ?? (settings.CameraIndex is null ? cameras.FirstOrDefault() : null);
        MicrophoneSelector.SelectedItem = FindSavedDevice(
            microphones, settings.MicrophoneIndex, settings.MicrophoneName)
            ?? (settings.MicrophoneIndex is null ? microphones.FirstOrDefault() : null);

        var status = errors.Count > 0
            ? string.Join(Environment.NewLine, errors)
            : cameras.Count == 0 || microphones.Count == 0
                ? "No se detectaron todos los dispositivos. Se enviará una imagen genérica o silencio cuando falten."
                : "Dispositivos detectados. La transmisión comenzará al conectar con la Mac.";

        if (settingsWarning is not null)
        {
            status = $"{settingsWarning}{Environment.NewLine}{status}";
        }

        StatusText.Text = status;
    }

    private void LoadSettings()
    {
        if (!File.Exists(settingsPath))
        {
            return;
        }

        try
        {
            settings = JsonSerializer.Deserialize<SenderSettings>(File.ReadAllText(settingsPath)) ?? new();
        }
        catch (JsonException exception)
        {
            settingsWarning = $"No se pudieron leer las preferencias guardadas: {exception.Message}";
        }
        catch (IOException exception)
        {
            settingsWarning = $"No se pudieron leer las preferencias guardadas: {exception.Message}";
        }
        catch (UnauthorizedAccessException exception)
        {
            settingsWarning = $"No se pudieron leer las preferencias guardadas: {exception.Message}";
        }
    }

    private void LoadStartupSetting()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath);
            updatingStartupCheckbox = true;
            StartupCheckBox.IsChecked = key?.GetValue(StartupValueName) is string;
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = $"No se pudo consultar el inicio automático: {exception.Message}";
        }
        catch (SecurityException exception)
        {
            StatusText.Text = $"No se pudo consultar el inicio automático: {exception.Message}";
        }
        finally
        {
            updatingStartupCheckbox = false;
        }
    }

    private void StartupCheckBox_Changed(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!IsLoaded || updatingStartupCheckbox)
        {
            return;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath, writable: true)
                ?? throw new IOException("No se pudo abrir la configuración de inicio de Windows.");

            if (StartupCheckBox.IsChecked == true)
            {
                var executablePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("No se pudo determinar la ruta de la aplicación.");
                key.SetValue(StartupValueName, $"\"{executablePath}\" {BackgroundArgument}");
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            }

            StatusText.Text = StartupCheckBox.IsChecked == true
                ? "La aplicación se iniciará en segundo plano al iniciar sesión en Windows."
                : "El inicio automático está desactivado.";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SecurityException
                or InvalidOperationException)
        {
            updatingStartupCheckbox = true;
            StartupCheckBox.IsChecked = StartupCheckBox.IsChecked != true;
            updatingStartupCheckbox = false;
            StatusText.Text = $"No se pudo actualizar el inicio automático: {exception.Message}";
        }
    }

    private void RefreshDevices_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        LoadDevices();
    }

    private void StartDiscovery()
    {
        try
        {
            deviceIdentity = DeviceIdentity.LoadOrCreate(identityPath);
            discoveryService = new ReceiverDiscoveryService();
            discoveryService.ReceiverFound += OnReceiverFound;
            ConnectionStatusText.Text = "Buscando automáticamente el receptor de Mac en la red local...";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or CryptographicException
                or SocketException or InvalidOperationException or PlatformNotSupportedException)
        {
            ConnectionStatusText.Text = $"No se pudo iniciar el descubrimiento automático: {exception.Message}";
        }
    }

    private void OnReceiverFound(ReceiverEndpoint endpoint)
    {
        Dispatcher.BeginInvoke(() =>
        {
            lastReceiver = endpoint;
            if (pairingClient is null &&
                !connectionAttemptInProgress &&
                !rejectedReceiverNames.Contains(endpoint.Name))
            {
                _ = ConnectAutomaticallyAsync(endpoint);
            }
        });
    }

    private async Task ConnectAutomaticallyAsync(ReceiverEndpoint endpoint)
    {
        if (deviceIdentity is null)
        {
            ConnectionStatusText.Text = "No está disponible la identidad segura de este emisor.";
            return;
        }

        connectionAttemptInProgress = true;
        ConnectionStatusText.Text = $"Mac «{endpoint.Name}» detectada. Verificando identidad...";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        connectCancellation = cancellation;

        try
        {
            var session = await PairingClient.ConnectAsync(
                endpoint,
                deviceIdentity,
                settings.TrustedReceiverPublicKey,
                ApproveReceiverAsync,
                cancellation.Token);
            if (session.IsDisconnected)
            {
                session.Dispose();
                throw new IOException("El receptor cerró la conexión durante el emparejamiento.");
            }
            pairingClient = session;
            session.Disconnected += () => Dispatcher.BeginInvoke(() => HandleDisconnection(session));
            settings.TrustedReceiverPublicKey = Convert.ToBase64String(session.ReceiverPublicKey);
            try
            {
                SaveSettings();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                StatusText.Text = $"No se pudo guardar la identidad de la Mac: {exception.Message}";
            }

            ConnectionStatusText.Text =
                $"Conexión segura con «{endpoint.Name}».";
            StartMediaCapture(session);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidDataException or ArgumentException
                or CryptographicException or System.Text.Json.JsonException or FormatException
                or OperationCanceledException or InvalidOperationException)
        {
            ConnectionStatusText.Text = $"Esperando una conexión con la Mac: {exception.Message}";
        }
        finally
        {
            connectionAttemptInProgress = false;
            if (ReferenceEquals(connectCancellation, cancellation))
            {
                connectCancellation = null;
            }
        }
    }

    private Task<bool> ApproveReceiverAsync(string receiverName, string fingerprint, bool identityChanged)
    {
        if (rejectedReceiverIdentities.Contains(fingerprint))
        {
            return Task.FromResult(false);
        }

        if (!IsVisible)
        {
            Show();
            Activate();
        }

        var title = identityChanged ? "Cambió la identidad de la Mac" : "¿Confiar en esta Mac?";
        var message = identityChanged
            ? $"La identidad de «{receiverName}» es distinta de la Mac emparejada anteriormente.\nHuella: {fingerprint}\n\n¿Deseas confiar en ella?"
            : $"Se encontró «{receiverName}» en la red local.\nHuella: {fingerprint}\n\n¿Es tu Mac? Si la apruebas, la conexión será automática en adelante.";
        var result = System.Windows.MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result == MessageBoxResult.Yes)
        {
            return Task.FromResult(true);
        }

        rejectedReceiverIdentities.Add(fingerprint);
        rejectedReceiverNames.Add(receiverName);
        return Task.FromResult(false);
    }

    private void HandleDisconnection(PairingClient session)
    {
        if (!ReferenceEquals(pairingClient, session))
        {
            return;
        }

        session.Dispose();
        mediaCapture?.Dispose();
        mediaCapture = null;
        MediaStatusText.Text = "Transmisión detenida; esperando la reconexión.";
        pairingClient = null;
        ConnectionStatusText.Text = "Conexión perdida. Buscando de nuevo el receptor...";
        if (lastReceiver is not null && !connectionAttemptInProgress)
        {
            _ = ConnectAutomaticallyAsync(lastReceiver);
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (System.Windows.Application.Current is App app && !app.ExitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        connectCancellation?.Cancel();
        mediaCapture?.Dispose();
        pairingClient?.Dispose();
        discoveryService?.Dispose();
        deviceIdentity?.Dispose();
    }

    private void SaveSelection_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (CameraSelector.SelectedItem is not CaptureDevice camera ||
            MicrophoneSelector.SelectedItem is not CaptureDevice microphone)
        {
            StatusText.Text = "Selecciona una cámara y un micrófono detectados para guardar la selección.";
            return;
        }

        settings.CameraIndex = camera.Index;
        settings.CameraName = camera.Name;
        settings.MicrophoneIndex = microphone.Index;
        settings.MicrophoneName = microphone.Name;

        try
        {
            SaveSettings();
            StatusText.Text = $"Selección guardada: {camera.Name} y {microphone.Name}.";
            settingsWarning = null;
            if (pairingClient is { IsDisconnected: false } session)
            {
                StartMediaCapture(session);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"No se pudo guardar la selección: {exception.Message}";
        }
    }

    private void SaveSettings()
    {
        var directory = Path.GetDirectoryName(settingsPath)
            ?? throw new InvalidOperationException("No se pudo determinar la carpeta de preferencias.");
        Directory.CreateDirectory(directory);
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings));
    }

    private void StartMediaCapture(PairingClient session)
    {
        mediaCapture?.Dispose();
        var camera = CameraSelector.SelectedItem as CaptureDevice;
        var microphone = MicrophoneSelector.SelectedItem as CaptureDevice;
        if (camera is not null)
        {
            settings.CameraIndex = camera.Index;
            settings.CameraName = camera.Name;
        }
        if (microphone is not null)
        {
            settings.MicrophoneIndex = microphone.Index;
            settings.MicrophoneName = microphone.Name;
        }

        try
        {
            SaveSettings();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"No se pudo guardar la selección actual: {exception.Message}";
        }

        try
        {
            var captureService = new MediaCaptureService(
                session,
                camera?.Index ?? settings.CameraIndex,
                microphone?.Index ?? settings.MicrophoneIndex);
            mediaCapture = captureService;
            captureService.StatusChanged += message =>
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (ReferenceEquals(pairingClient, session) &&
                            ReferenceEquals(mediaCapture, captureService))
                        {
                            MediaStatusText.Text = message;
                        }
                    });
                }
            };
            captureService.Start();
        }
        catch (Exception exception) when (
            exception is OpenCVException or InvalidOperationException)
        {
            mediaCapture?.Dispose();
            mediaCapture = null;
            MediaStatusText.Text = $"No se pudo iniciar la captura: {exception.Message}";
        }
    }

    private static CaptureDevice? FindSavedDevice(
        IEnumerable<CaptureDevice> devices,
        int? savedIndex,
        string? savedName)
    {
        return savedIndex is null || savedName is null
            ? null
            : devices.FirstOrDefault(device => device.Index == savedIndex && device.Name == savedName);
    }

    public sealed class SenderSettings
    {
        public SenderSettings()
        {
        }

        public int? CameraIndex { get; set; }
        public string? CameraName { get; set; }
        public int? MicrophoneIndex { get; set; }
        public string? MicrophoneName { get; set; }
        public string? TrustedReceiverPublicKey { get; set; }
    }

    private sealed record CaptureDevice(int Index, string Name);
}
