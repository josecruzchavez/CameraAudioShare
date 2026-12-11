using Forms = System.Windows.Forms;
using System.Diagnostics;

namespace ShareCameraAudioSender;

public partial class App : System.Windows.Application
{
    private Forms.NotifyIcon? trayIcon;
    private System.Drawing.Icon? trayIconImage;
    private System.IO.MemoryStream? trayIconStream;
    private Forms.ContextMenuStrip? trayMenu;
    private Uri? pendingReleaseUrl;

    public bool ExitRequested { get; private set; }

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        CreateTrayIcon();
        window.StartReleaseChecks();

        if (!e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase))
        {
            window.Show();
        }
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        trayIcon?.Dispose();
        trayIconImage?.Dispose();
        trayIconStream?.Dispose();
        trayMenu?.Dispose();
        base.OnExit(e);
    }

    public void ShowMainWindow()
    {
        if (MainWindow is not MainWindow window)
        {
            return;
        }

        window.Show();
        if (window.WindowState == System.Windows.WindowState.Minimized)
        {
            window.WindowState = System.Windows.WindowState.Normal;
        }

        window.Activate();
    }

    internal void NotifyUpdateAvailable(ReleaseUpdate update)
    {
        if (trayIcon is null)
        {
            UpdateCheckLog.Write("No se pudo mostrar el aviso de actualización: el icono del área de notificación no está disponible.");
            return;
        }

        pendingReleaseUrl = update.ReleaseUrl;
        trayIcon.BalloonTipTitle = "Actualización disponible";
        trayIcon.BalloonTipText =
            $"GDW Camera & Audio Sender {update.Version} está disponible. Haz clic para abrir GitHub y descargarla manualmente.";
        trayIcon.BalloonTipIcon = Forms.ToolTipIcon.Info;
        trayIcon.ShowBalloonTip(10000);
    }

    private void CreateTrayIcon()
    {
        trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Abrir GDW Camera & Audio Sender", null, (_, _) => ShowMainWindow());
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add("Salir", null, (_, _) => ExitApplication());

        var iconResource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Assets/gdw-camera-audio.ico", UriKind.Absolute));
        if (iconResource is null)
        {
            throw new InvalidOperationException("No se encontró el icono de la aplicación.");
        }

        trayIconStream = new System.IO.MemoryStream();
        using (iconResource.Stream)
        {
            iconResource.Stream.CopyTo(trayIconStream);
        }
        trayIconStream.Position = 0;
        trayIconImage = new System.Drawing.Icon(trayIconStream);

        trayIcon = new Forms.NotifyIcon
        {
            Icon = trayIconImage,
            Text = "GDW Camera & Audio Sender",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };
        trayIcon.BalloonTipClicked += (_, _) => OpenReleasePage();
    }

    private void OpenReleasePage()
    {
        if (pendingReleaseUrl is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(pendingReleaseUrl.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            UpdateCheckLog.Write("No se pudo abrir la página de GitHub Releases.", exception);
            System.Windows.MessageBox.Show(
                $"No se pudo abrir el enlace de descarga: {exception.Message}",
                "No se pudo abrir la página de la release",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
        catch (InvalidOperationException exception)
        {
            UpdateCheckLog.Write("No se pudo iniciar el navegador para GitHub Releases.", exception);
            System.Windows.MessageBox.Show(
                $"No se pudo abrir el enlace de descarga: {exception.Message}",
                "No se pudo abrir la página de la release",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    private void ExitApplication()
    {
        ExitRequested = true;
        Shutdown();
    }
}
