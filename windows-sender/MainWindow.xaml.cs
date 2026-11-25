using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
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
    private bool updatingDevices;
    private bool cameraPreviewEnabled;
    private PairingClient? pairingClient;
    private MediaCaptureService? mediaCapture;
    private CancellationTokenSource? connectCancellation;
    private DeviceIdentity? deviceIdentity;
    private ReceiverDiscoveryService? discoveryService;
    private ReceiverEndpoint? lastReceiver;
    private ReceiverEndpoint? currentReceiver;
    private bool connectionAttemptInProgress;
    private int connectionAttemptVersion;
    private readonly HashSet<string> rejectedReceiverIdentities = new(StringComparer.Ordinal);
    private readonly HashSet<string> rejectedReceiverNames = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        LoadDevices();
        LoadStartupSetting();
        Closing += MainWindow_Closing;
        IsVisibleChanged += MainWindow_IsVisibleChanged;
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

        updatingDevices = true;
        try
        {
            CameraSelector.ItemsSource = cameras;
            MicrophoneSelector.ItemsSource = microphones;
            CameraSelector.SelectedItem = FindSavedDevice(cameras, settings.CameraIndex, settings.CameraName)
                ?? (settings.CameraIndex is null ? cameras.FirstOrDefault() : null);
            MicrophoneSelector.SelectedItem = FindSavedDevice(
                microphones, settings.MicrophoneIndex, settings.MicrophoneName)
                ?? (settings.MicrophoneIndex is null ? microphones.FirstOrDefault() : null);
        }
        finally
        {
            updatingDevices = false;
        }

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
        RestartCaptureForCurrentSelection();
    }

    private void CopyDiagnostics_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var diagnostics = string.Join(
            Environment.NewLine,
            $"Conexión: {ConnectionStatusText.Text}",
            $"Captura: {MediaStatusText.Text}",
            $"Estado: {StatusText.Text}");
        try
        {
            System.Windows.Clipboard.SetText(diagnostics);
            StatusText.Text = "Mensajes copiados al portapapeles.";
        }
        catch (Exception exception) when (
            exception is ExternalException or InvalidOperationException or ThreadStateException)
        {
            StatusText.Text = $"No se pudieron copiar los mensajes: {exception.Message}";
        }
    }

    private void CaptureDevice_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsLoaded && !updatingDevices)
        {
            RestartCaptureForCurrentSelection();
        }
    }

    private void CameraPreviewButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (CameraSelector.SelectedItem is not CaptureDevice)
        {
            CameraPreviewStatus("Selecciona una cámara detectada para probarla.");
            return;
        }

        cameraPreviewEnabled = !cameraPreviewEnabled;
        CameraPreviewButton.Content = cameraPreviewEnabled ? "Ocultar vista previa" : "Ver vista previa";
        if (cameraPreviewEnabled)
        {
            CameraPreviewStatus("Iniciando vista previa local...");
        }
        else
        {
            CameraPreviewImage.Source = null;
            CameraPreviewImage.Visibility = Visibility.Collapsed;
            CameraPreviewPlaceholder.Text = "La vista previa está apagada";
            CameraPreviewPlaceholder.Visibility = Visibility.Visible;
        }

        if (mediaCapture is null)
        {
            RestartCaptureForCurrentSelection();
        }
        else
        {
            mediaCapture.SetCameraPreviewEnabled(cameraPreviewEnabled);
        }
    }

    private void CameraPreviewStatus(string message)
    {
        CameraPreviewPlaceholder.Text = message;
        CameraPreviewPlaceholder.Visibility = Visibility.Visible;
        CameraPreviewImage.Visibility = Visibility.Collapsed;
        CameraPreviewImage.Source = null;
    }

    private void MainWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            RestartCaptureForCurrentSelection();
            return;
        }

        if (pairingClient is null || pairingClient.IsDisconnected)
        {
            mediaCapture?.Dispose();
            mediaCapture = null;
            UpdateMicrophoneLevel(0);
        }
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

        var attemptVersion = connectionAttemptVersion;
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
            if (attemptVersion != connectionAttemptVersion)
            {
                session.Dispose();
                return;
            }
            if (session.IsDisconnected)
            {
                session.Dispose();
                throw new IOException("El receptor cerró la conexión durante el emparejamiento.");
            }
            pairingClient = session;
            currentReceiver = endpoint;
            session.Disconnected += () => Dispatcher.BeginInvoke(() => HandleDisconnection(session));
            session.CameraUsageChanged += isInUse => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(pairingClient, session))
                {
                    mediaCapture?.SetRemoteCameraInUse(isInUse);
                }
            });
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
            if (attemptVersion == connectionAttemptVersion)
            {
                ConnectionStatusText.Text = $"Esperando una conexión con la Mac: {exception.Message}";
            }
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

        var dialog = new ReceiverApprovalWindow(receiverName, fingerprint, identityChanged)
        {
            Owner = this
        };
        var approved = dialog.ShowDialog() == true;
        if (approved)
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
        CaptureMetricsText.Text = "Sin captura activa.";
        MediaStatusText.Text = "Transmisión detenida; esperando la reconexión.";
        pairingClient = null;
        currentReceiver = null;
        ConnectionStatusText.Text = "Conexión perdida. Buscando de nuevo el receptor...";
        if (IsVisible)
        {
            StartLocalMonitoring();
        }
        if (lastReceiver is not null && !connectionAttemptInProgress)
        {
            _ = ConnectAutomaticallyAsync(lastReceiver);
        }
    }

    private void ChangeReceiver_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var receiverToForget = currentReceiver ?? lastReceiver;
        connectionAttemptVersion++;
        connectCancellation?.Cancel();

        var previousSession = pairingClient;
        pairingClient = null;
        previousSession?.Dispose();
        mediaCapture?.Dispose();
        mediaCapture = null;
        CaptureMetricsText.Text = "Sin captura activa.";
        currentReceiver = null;
        settings.TrustedReceiverPublicKey = null;
        lastReceiver = null;
        UpdateMicrophoneLevel(0);
        MediaStatusText.Text = "Transmisión detenida; esperando otra Mac.";

        try
        {
            SaveSettings();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"No se pudo olvidar la identidad guardada de la Mac: {exception.Message}";
        }

        ConnectionStatusText.Text = receiverToForget is null
            ? "Identidad guardada eliminada. Buscando una Mac..."
            : $"Conexión con «{receiverToForget.Name}» eliminada. Confirma la Mac que quieras enlazar.";
        if (IsVisible)
        {
            StartLocalMonitoring();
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
            RestartCaptureForCurrentSelection();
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

    private void StartLocalMonitoring()
    {
        StartCaptureService(session: null, persistSelection: false);
    }

    private void StartMediaCapture(PairingClient session)
    {
        StartCaptureService(session, persistSelection: true);
    }

    private void RestartCaptureForCurrentSelection()
    {
        if (pairingClient is { IsDisconnected: false } session)
        {
            StartCaptureService(session, persistSelection: false);
        }
        else
        {
            StartLocalMonitoring();
        }
    }

    private void StartCaptureService(PairingClient? session, bool persistSelection)
    {
        mediaCapture?.Dispose();
        mediaCapture = null;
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

        if (persistSelection)
        {
            try
            {
                SaveSettings();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                StatusText.Text = $"No se pudo guardar la selección actual: {exception.Message}";
            }
        }

        try
        {
            CaptureMetricsText.Text = "Esperando cuadros...";
            var captureService = new MediaCaptureService(
                session,
                camera?.Index ?? settings.CameraIndex,
                camera?.Name ?? settings.CameraName,
                microphone?.Index ?? settings.MicrophoneIndex,
                cameraPreviewEnabled);
            if (session is not null)
            {
                captureService.SetRemoteCameraInUse(session.CameraInUse);
            }
            mediaCapture = captureService;
            captureService.CaptureMetricsChanged += message =>
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (ReferenceEquals(mediaCapture, captureService))
                        {
                            CaptureMetricsText.Text = message;
                        }
                    });
                }
            };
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
            captureService.PreviewFrameAvailable += frame =>
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (ReferenceEquals(mediaCapture, captureService) && cameraPreviewEnabled)
                        {
                            ShowCameraFrame(frame);
                        }
                    });
                }
            };
            captureService.AudioLevelChanged += level =>
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (ReferenceEquals(mediaCapture, captureService))
                        {
                            UpdateMicrophoneLevel(level);
                        }
                    });
                }
            };
            captureService.Start();
        }
        catch (Exception exception) when (
            exception is OpenCVException or InvalidOperationException or ArgumentException)
        {
            mediaCapture?.Dispose();
            mediaCapture = null;
            MediaStatusText.Text = $"No se pudo iniciar la captura local: {exception.Message}";
            UpdateMicrophoneLevel(0);
            if (cameraPreviewEnabled)
            {
                CameraPreviewStatus($"No se pudo iniciar la cámara: {exception.Message}");
            }
        }
    }

    private void ShowCameraFrame(byte[] frame)
    {
        try
        {
            using var stream = new MemoryStream(frame, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            CameraPreviewImage.Source = image;
            CameraPreviewImage.Visibility = Visibility.Visible;
            CameraPreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (
            exception is IOException or FormatException or NotSupportedException)
        {
            CameraPreviewStatus($"No se pudo mostrar la imagen de la cámara: {exception.Message}");
        }
    }

    private void UpdateMicrophoneLevel(float level)
    {
        var percentage = Math.Clamp(level * 100, 0, 100);
        MicrophoneLevelBar.Value = percentage;
        MicrophoneLevelText.Text = percentage >= 3
            ? $"Señal recibida: {percentage:0}%"
            : "Esperando señal...";
        MicrophoneLevelText.Foreground = percentage >= 3
            ? System.Windows.Media.Brushes.ForestGreen
            : System.Windows.Media.Brushes.Gray;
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
