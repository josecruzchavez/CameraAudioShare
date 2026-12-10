using Velopack;
using Velopack.Sources;

namespace ShareCameraAudioSender;

internal sealed class UpdateService
{
    private const string RepositoryUrl = "https://github.com/josecruzchavez/CameraAudioShare";
    private readonly UpdateManager updateManager = new(
        new GithubSource(RepositoryUrl, accessToken: string.Empty, prerelease: false));

    public bool IsInstalled => updateManager.IsInstalled;

    public Task<UpdateInfo?> CheckForUpdatesAsync()
    {
        return updateManager.CheckForUpdatesAsync();
    }

    public Task DownloadUpdatesAsync(UpdateInfo updateInfo)
    {
        return updateManager.DownloadUpdatesAsync(updateInfo);
    }

    public void ApplyUpdatesAndRestart(UpdateInfo updateInfo)
    {
        updateManager.ApplyUpdatesAndRestart(updateInfo);
    }
}
