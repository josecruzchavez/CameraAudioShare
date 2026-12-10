using Forms = System.Windows.Forms;

namespace ShareCameraAudioSender;

public partial class App : System.Windows.Application
{
    private Forms.NotifyIcon? trayIcon;
    private System.Drawing.Icon? trayIconImage;
    private System.IO.MemoryStream? trayIconStream;
    private Forms.ContextMenuStrip? trayMenu;

    public bool ExitRequested { get; private set; }

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        CreateTrayIcon();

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
    }

    private void ExitApplication()
    {
        ExitRequested = true;
        Shutdown();
    }
}
