using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using OpenCvSharp;
using Velopack;

namespace ShareCameraAudioSender;

public partial class MainWindow : System.Windows.Window
{
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "GDW-ShareCameraAudio";
    private const string BackgroundArgument = "--background";
    private static readonly VideoResolutionOption[] VideoResolutionOptions =
    [
        new("720p · 1280 × 720", VideoResolution.Hd720p),
        new("1080p · 1920 × 1080", VideoResolution.FullHd1080p)
    ];
    private static readonly VideoEncodingOption[] VideoEncodingOptions =
    [
        new("JPEG · compatible", VideoEncoding.Jpeg),
        new("H.264 NVENC", VideoEncoding.H264Nvenc),
        new("AV1 NVENC", VideoEncoding.Av1Nvenc)
    ];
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
    private bool updateCheckInProgress;
    private readonly UpdateService updateService = new();
    private UpdateInfo? availableUpdate;
    private PairingClient? pairingClient;
    private MediaCaptureService? mediaCapture;
    private CancellationTokenSource? connectCancellation;
    private DeviceIdentity? deviceIdentity;
    private ReceiverDiscoveryService? discoveryService;
    private ReceiverEndpoint? lastReceiver;
    private ReceiverEndpoint? currentReceiver;
    private readonly List<ReceiverEndpoint> discoveredReceiverEndpoints = new();
    private CancellationTokenSource? discoveryBatchCancellation;
    private string? pendingReceiverName;
    private bool connectionAttemptInProgress;
    private int connectionAttemptVersion;
    private readonly HashSet<string> rejectedReceiverIdentities = new(StringComparer.Ordinal);
    private readonly HashSet<string> rejectedReceiverNames = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        var isVelopackInstall = updateService.IsInstalled;
        UpdateCard.Visibility = isVelopackInstall ? Visibility.Visible : Visibility.Collapsed;
        LoadSettings();
        LoadDevices();
        LoadStartupSetting();
        Closing += MainWindow_Closing;
        IsVisibleChanged += MainWindow_IsVisibleChanged;
        StartDiscovery();
        if (isVelopackInstall)
        {
            Dispatcher.BeginInvoke(new Action(() => _ = CheckForUpdatesAsync(manual: false)));
        }
    }

    private async void CheckUpdatesButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(manual: true);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (updateCheckInProgress)
        {
            return;
        }

        updateCheckInProgress = true;
        CheckUpdatesButton.IsEnabled = false;
        if (manual)
        {
            UpdateStatusText.Text = "Buscando actualizaciones...";
        }

        try
        {
            if (availableUpdate is not null)
            {
                await OfferUpdateInstallAsync(availableUpdate);
                return;
            }

            if (!updateService.IsInstalled)
            {
                UpdateCheckLog.Write(
                    "No se encontró actualización: esta ejecución no está instalada mediante Velopack.");
                SetNoUpdatesStatus(manual);
                return;
            }

            var update = await updateService.CheckForUpdatesAsync();
            if (update is null)
            {
                UpdateCheckLog.Write("No se encontró una actualización disponible.");
                SetNoUpdatesStatus(manual);
                return;
            }

            availableUpdate = update;
            CheckUpdatesButton.Content = "Instalar actualización";
            UpdateStatusText.Text =
                $"Está disponible la versión {update.TargetFullRelease.Version}.";
            UpdateCheckLog.Write($"Se encontró la versión {update.TargetFullRelease.Version}.");

            if (manual)
            {
                await OfferUpdateInstallAsync(update);
            }
        }
        catch (Exception exception)
        {
            availableUpdate = null;
            CheckUpdatesButton.Content = "Buscar actualizaciones";
            UpdateCheckLog.Write(
                "No se encontró actualización; no se pudo consultar el origen de GitHub.",
                exception);
            SetNoUpdatesStatus(manual);
        }
        finally
        {
            updateCheckInProgress = false;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async Task OfferUpdateInstallAsync(UpdateInfo update)
    {
        var version = update.TargetFullRelease.Version.ToString();
        var result = System.Windows.MessageBox.Show(
            this,
            $"Está disponible la versión {version}. ¿Instalarla ahora y reiniciar la aplicación? " +
            "La transmisión actual de cámara y audio se interrumpirá.",
            "Actualización disponible",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Information);

        if (result != System.Windows.MessageBoxResult.Yes)
        {
            UpdateStatusText.Text =
                $"La versión {version} está disponible. Pulsa «Instalar actualización» cuando quieras aplicarla.";
            UpdateCheckLog.Write($"El usuario pospuso la instalación de la versión {version}.");
            return;
        }

        UpdateStatusText.Text = $"Descargando la versión {version}...";
        try
        {
            await updateService.DownloadUpdatesAsync(update);
            UpdateCheckLog.Write($"Se descargó la versión {version}; se reiniciará para aplicarla.");
            updateService.ApplyUpdatesAndRestart(update);
        }
        catch (Exception exception)
        {
            UpdateCheckLog.Write($"No se pudo descargar o aplicar la versión {version}.", exception);
            UpdateStatusText.Text = "No se pudo completar la actualización. Inténtalo de nuevo más tarde.";
        }
    }

    private void SetNoUpdatesStatus(bool manual)
    {
        if (manual)
        {
            UpdateStatusText.Text = "No hay actualizaciones disponibles.";
        }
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
            using var enumerator = new MMDeviceEnumerator();
            var microphoneIndex = 0;
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    microphones.Add(new CaptureDevice(microphoneIndex++, device.FriendlyName, device.ID));
                }
            }
        }
        catch (COMException exception)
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
            MicrophoneSelector.SelectedItem = microphones.FirstOrDefault(device =>
                    string.Equals(device.EndpointId, settings.MicrophoneEndpointId, StringComparison.OrdinalIgnoreCase))
                ?? FindSavedDevice(
                    microphones, settings.MicrophoneIndex, settings.MicrophoneName)
                ?? (settings.MicrophoneIndex is null ? microphones.FirstOrDefault() : null);
            VideoResolutionSelector.ItemsSource = VideoResolutionOptions;
            VideoResolutionSelector.DisplayMemberPath = nameof(VideoResolutionOption.Label);
            VideoResolutionSelector.SelectedValuePath = nameof(VideoResolutionOption.Value);
            VideoResolutionSelector.SelectedValue = settings.VideoResolution;
            VideoEncodingSelector.ItemsSource = VideoEncodingOptions;
            VideoEncodingSelector.DisplayMemberPath = nameof(VideoEncodingOption.Label);
            VideoEncodingSelector.SelectedValuePath = nameof(VideoEncodingOption.Value);
            VideoEncodingSelector.SelectedValue = settings.VideoEncoding;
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
            if (!Enum.IsDefined(typeof(VideoResolution), settings.VideoResolution))
            {
                settings.VideoResolution = VideoResolution.Hd720p;
                settingsWarning = "La resolución guardada no era válida; se restauró 720p.";
            }
            if (!Enum.IsDefined(typeof(VideoEncoding), settings.VideoEncoding))
            {
                settings.VideoEncoding = VideoEncoding.Jpeg;
                settingsWarning = "La codificación guardada no era válida; se restauró JPEG.";
            }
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
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: true);
            var startupCommand = key?.GetValue(StartupValueName) as string;
            updatingStartupCheckbox = true;
            StartupCheckBox.IsChecked = startupCommand is not null;
            if (startupCommand is not null &&
                key is not null &&
                Environment.ProcessPath is string executablePath)
            {
                key.SetValue(StartupValueName, $"\"{executablePath}\" {BackgroundArgument}");
            }
        }
        catch (IOException exception)
        {
            StatusText.Text = $"No se pudo consultar el inicio automático: {exception.Message}";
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

    private void RestartAudioButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (mediaCapture is null)
        {
            MediaStatusText.Text = "No hay una captura activa de audio para reiniciar.";
            return;
        }

        mediaCapture.RestartAudioCapture();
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

    private void AboutLink_RequestNavigate(
        object sender,
        System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = e.Uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or InvalidOperationException
                or System.Security.SecurityException)
        {
            StatusText.Text = $"No se pudo abrir el enlace: {exception.Message}";
        }
    }

    private void CaptureDevice_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsLoaded && !updatingDevices)
        {
            if (ReferenceEquals(sender, VideoResolutionSelector) &&
                VideoResolutionSelector.SelectedValue is VideoResolution resolution)
            {
                settings.VideoResolution = resolution;
            }
            if (ReferenceEquals(sender, VideoEncodingSelector) &&
                VideoEncodingSelector.SelectedValue is VideoEncoding videoEncoding)
            {
                settings.VideoEncoding = videoEncoding;
            }
            if ((ReferenceEquals(sender, CameraSelector) ||
                 ReferenceEquals(sender, MicrophoneSelector)) &&
                CameraSelector.SelectedItem is CaptureDevice camera &&
                MicrophoneSelector.SelectedItem is CaptureDevice microphone)
            {
                settings.CameraIndex = camera.Index;
                settings.CameraName = camera.Name;
                settings.MicrophoneIndex = microphone.Index;
                settings.MicrophoneName = microphone.Name;
                settings.MicrophoneEndpointId = microphone.EndpointId;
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

            RestartCaptureForCurrentSelection();
        }
    }

    private async void CameraPreviewButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (CameraSelector.SelectedItem is not CaptureDevice)
        {
            CameraPreviewStatus("Selecciona una cámara detectada para probarla.");
            return;
        }

        cameraPreviewEnabled = !cameraPreviewEnabled;
        ApplyCameraPreviewState(cameraPreviewEnabled, restartCaptureIfMissing: true);

        var session = pairingClient;
        if (session is null || session.IsDisconnected)
        {
            return;
        }

        try
        {
            await session.SendWindowsPreviewStateAsync(cameraPreviewEnabled, CancellationToken.None);
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or CryptographicException or InvalidOperationException)
        {
            if (ReferenceEquals(pairingClient, session))
            {
                StatusText.Text =
                    $"No se pudo sincronizar la vista previa con la Mac: {exception.Message}";
            }
        }
    }

    private void CameraPreviewSurface_MouseLeftButtonUp(
        object sender,
        System.Windows.Input.MouseButtonEventArgs e)
    {
        CameraPreviewButton_Click(sender, e);
    }

    private void ApplyCameraPreviewState(bool enabled, bool restartCaptureIfMissing = false)
    {
        cameraPreviewEnabled = enabled;
        CameraPreviewButton.Content = enabled ? "Ocultar vista previa" : "Ver vista previa";
        if (enabled)
        {
            CameraPreviewStatus("Iniciando vista previa...");
        }
        else
        {
            CameraPreviewImage.Source = null;
            CameraPreviewImage.Visibility = Visibility.Collapsed;
            CameraPreviewPlaceholder.Text = "La vista previa está apagada. Actívala para que la Mac reciba la señal de cámara.";
            CameraPreviewPlaceholder.Visibility = Visibility.Visible;
        }

        if (mediaCapture is not null)
        {
            mediaCapture.SetCameraPreviewEnabled(enabled);
        }
        else if (restartCaptureIfMissing)
        {
            RestartCaptureForCurrentSelection();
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
            if (!discoveredReceiverEndpoints.Contains(endpoint))
            {
                discoveredReceiverEndpoints.Add(endpoint);
            }

            if (pairingClient is not null ||
                connectionAttemptInProgress ||
                rejectedReceiverNames.Contains(endpoint.Name))
            {
                return;
            }

            pendingReceiverName ??= endpoint.Name;
            if (string.Equals(pendingReceiverName, endpoint.Name, StringComparison.OrdinalIgnoreCase))
            {
                ScheduleReceiverConnection();
            }
        });
    }

    private void ScheduleReceiverConnection()
    {
        discoveryBatchCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        discoveryBatchCancellation = cancellation;
        _ = ConnectAfterDiscoveryBatchAsync(cancellation);
    }

    private async Task ConnectAfterDiscoveryBatchAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellation.Token);
            if (!ReferenceEquals(discoveryBatchCancellation, cancellation))
            {
                return;
            }

            discoveryBatchCancellation = null;
            var receiverName = pendingReceiverName;
            pendingReceiverName = null;
            if (receiverName is null || pairingClient is not null || connectionAttemptInProgress)
            {
                return;
            }

            var endpoints = GetKnownReceiverEndpoints(receiverName);
            if (endpoints.Count > 0)
            {
                await ConnectAutomaticallyAsync(endpoints);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(discoveryBatchCancellation, cancellation))
            {
                discoveryBatchCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private IReadOnlyList<ReceiverEndpoint> GetKnownReceiverEndpoints(string receiverName)
    {
        return discoveredReceiverEndpoints
            .Where(endpoint => string.Equals(
                endpoint.Name,
                receiverName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private async Task ConnectAutomaticallyAsync(IReadOnlyList<ReceiverEndpoint> endpoints)
    {
        if (deviceIdentity is null)
        {
            ConnectionStatusText.Text = "No está disponible la identidad segura de este emisor.";
            return;
        }

        if (endpoints.Count == 0)
        {
            return;
        }

        var attemptVersion = connectionAttemptVersion;
        connectionAttemptInProgress = true;
        ConnectionStatusText.Text =
            $"Mac «{endpoints[0].Name}» detectada. Priorizando Ethernet; Wi-Fi quedará como respaldo...";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        connectCancellation = cancellation;

        try
        {
            var localInterfaces = LocalNetworkInterfaceSelector.GetAvailableAddresses();
            if (localInterfaces.Count == 0)
            {
                throw new IOException("No hay adaptadores Ethernet o Wi-Fi activos con una dirección IPv4.");
            }

            var candidates = localInterfaces
                .OrderBy(localInterface => localInterface.InterfaceType == "Ethernet" ? 0 : 1)
                .SelectMany(localInterface => endpoints.Select(endpoint =>
                    new ReceiverConnectionCandidate(endpoint, localInterface)))
                .ToArray();
            var session = await PairingClient.ConnectAsync(
                candidates,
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
            currentReceiver = session.SelectedReceiver;
            session.Disconnected += () => Dispatcher.BeginInvoke(() => HandleDisconnection(session));
            session.CameraPreviewChanged += enabled => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(pairingClient, session))
                {
                    ApplyCameraPreviewState(enabled);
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
                $"Conexión segura con «{session.SelectedReceiver.Name}» por " +
                $"{session.LocalInterface.InterfaceType} «{session.LocalInterface.InterfaceName}» " +
                $"({session.LocalAddress}) hacia {session.SelectedReceiver.Address}.";
            StartMediaCapture(session);
            ApplyCameraPreviewState(session.RemotePreviewEnabled);
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidDataException or ArgumentException
                or CryptographicException or System.Text.Json.JsonException or FormatException
                or OperationCanceledException or InvalidOperationException or NetworkInformationException)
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

        var receiverName = currentReceiver?.Name ?? lastReceiver?.Name;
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
        if (receiverName is not null && !connectionAttemptInProgress)
        {
            var endpoints = GetKnownReceiverEndpoints(receiverName);
            if (endpoints.Count == 0 && lastReceiver is not null)
            {
                endpoints = [lastReceiver];
            }
            _ = ConnectAutomaticallyAsync(endpoints);
        }
    }

    private void ChangeReceiver_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var receiverToForget = currentReceiver ?? lastReceiver;
        connectionAttemptVersion++;
        connectCancellation?.Cancel();
        discoveryBatchCancellation?.Cancel();
        pendingReceiverName = null;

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
        discoveryBatchCancellation?.Cancel();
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
        settings.MicrophoneEndpointId = microphone.EndpointId;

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
            settings.MicrophoneEndpointId = microphone.EndpointId;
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
                microphone?.EndpointId ?? settings.MicrophoneEndpointId,
                settings.VideoResolution,
                settings.VideoEncoding,
                cameraPreviewEnabled);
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
        MicrophoneLevelText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            percentage >= 3 ? "AccentDarkBrush" : "MutedBrush");
    }

    private static CaptureDevice? FindSavedDevice(
        IEnumerable<CaptureDevice> devices,
        int? savedIndex,
        string? savedName)
    {
        if (savedName is null)
        {
            return null;
        }

        var matches = devices
            .Where(device => string.Equals(device.Name, savedName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.FirstOrDefault(device => device.Index == savedIndex)
            ?? (matches.Length == 1 ? matches[0] : null);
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
        public string? MicrophoneEndpointId { get; set; }
        public VideoResolution VideoResolution { get; set; } = VideoResolution.Hd720p;
        public VideoEncoding VideoEncoding { get; set; } = VideoEncoding.Jpeg;
        public string? TrustedReceiverPublicKey { get; set; }
    }

    private sealed record VideoResolutionOption(string Label, VideoResolution Value);
    private sealed record VideoEncodingOption(string Label, VideoEncoding Value);

    private sealed record CaptureDevice(int Index, string Name, string? EndpointId = null);
}
