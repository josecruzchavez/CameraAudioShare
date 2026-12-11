using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShareCameraAudioSender;

internal sealed class ReleaseChecker
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(72);

    private const string ReleaseApiUrl =
        "https://api.github.com/repos/josecruzchavez/CameraAudioShare/releases/latest";
    private static readonly HttpClient HttpClient = new(new HttpClientHandler
    {
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private readonly string statePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GDW",
        "ShareCameraAudio",
        "release-check.json");
    private bool checkInProgress;

    internal static string? InstalledVersion => GetInstalledVersion()?.ToString(3);

    public async Task<ReleaseUpdate?> CheckForUpdateIfDueAsync()
    {
        if (checkInProgress)
        {
            return null;
        }

        var state = ReadState();
        var now = DateTimeOffset.UtcNow;
        if (state.LastCheckUtc is { } lastCheck
            && now - lastCheck < CheckInterval)
        {
            return null;
        }

        state.LastCheckUtc = now;
        SaveState(state);
        checkInProgress = true;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.ParseAdd("GDW-CameraAudioShare");

            using var response = await HttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
            {
                UpdateCheckLog.Write(
                    $"No se pudo consultar la release de GitHub. HTTP {(int)response.StatusCode}.");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            var release = await JsonSerializer.DeserializeAsync<LatestRelease>(stream);
            if (release is null
                || !TryParseWindowsVersion(release.Body, out var availableVersion)
                || !Uri.TryCreate(release.HtmlUrl, UriKind.Absolute, out var releaseUrl)
                || !IsTrustedReleaseUrl(releaseUrl))
            {
                UpdateCheckLog.Write("GitHub devolvió información de release de Windows no válida.");
                return null;
            }

            var installedVersion = GetInstalledVersion();
            if (installedVersion is null)
            {
                UpdateCheckLog.Write("No se pudo determinar la versión instalada de GDW Camera & Audio Sender.");
                return null;
            }

            return availableVersion > installedVersion
                ? new ReleaseUpdate(availableVersion.ToString(3), releaseUrl)
                : null;
        }
        catch (HttpRequestException exception)
        {
            UpdateCheckLog.Write("Falló la conexión con GitHub al buscar actualizaciones.", exception);
        }
        catch (TaskCanceledException exception)
        {
            UpdateCheckLog.Write("La consulta de actualizaciones a GitHub agotó el tiempo de espera.", exception);
        }
        catch (JsonException exception)
        {
            UpdateCheckLog.Write("GitHub devolvió una respuesta JSON no válida.", exception);
        }
        catch (IOException exception)
        {
            UpdateCheckLog.Write("No se pudo leer la respuesta de actualización.", exception);
        }
        finally
        {
            checkInProgress = false;
        }

        return null;
    }

    private CheckState ReadState()
    {
        if (!File.Exists(statePath))
        {
            return new CheckState();
        }

        try
        {
            return JsonSerializer.Deserialize<CheckState>(File.ReadAllText(statePath))
                ?? new CheckState();
        }
        catch (JsonException exception)
        {
            UpdateCheckLog.Write("El estado de comprobación de releases no es válido.", exception);
        }
        catch (IOException exception)
        {
            UpdateCheckLog.Write("No se pudo leer el estado de comprobación de releases.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            UpdateCheckLog.Write("No se tiene permiso para leer el estado de comprobación de releases.", exception);
        }

        return new CheckState();
    }

    private void SaveState(CheckState state)
    {
        try
        {
            var directory = Path.GetDirectoryName(statePath)
                ?? throw new InvalidOperationException("No se pudo determinar la carpeta del estado de releases.");
            Directory.CreateDirectory(directory);
            File.WriteAllText(statePath, JsonSerializer.Serialize(state));
        }
        catch (IOException exception)
        {
            UpdateCheckLog.Write("No se pudo guardar la fecha de comprobación de releases.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            UpdateCheckLog.Write("No se tiene permiso para guardar la fecha de comprobación de releases.", exception);
        }
        catch (SecurityException exception)
        {
            UpdateCheckLog.Write("Windows bloqueó el guardado del estado de releases.", exception);
        }
        catch (InvalidOperationException exception)
        {
            UpdateCheckLog.Write("No se pudo determinar dónde guardar el estado de releases.", exception);
        }
    }

    private static Version? GetInstalledVersion()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        return version is { Major: >= 0, Minor: >= 0, Build: >= 0 }
            ? new Version(version.Major, version.Minor, version.Build)
            : null;
    }

    private static bool TryParseWindowsVersion(string? releaseNotes, out Version version)
    {
        if (releaseNotes is not null)
        {
            foreach (var sourceLine in releaseNotes.Split(
                new[] { "\r\n", "\n" },
                StringSplitOptions.None))
            {
                var line = sourceLine
                    .Replace("*", string.Empty, StringComparison.Ordinal)
                    .Replace("`", string.Empty, StringComparison.Ordinal)
                    .Trim()
                    .TrimStart('-', ' ', '\t');
                var separator = line.IndexOf(':');
                if (separator < 0
                    || !line[..separator].Trim().Equals(
                        "Windows Sender",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = line[(separator + 1)..].Trim();
                if (value.StartsWith('v') || value.StartsWith('V'))
                {
                    value = value[1..];
                }

                var components = value.Split('.');
                if (components.Length == 3
                    && components.All(component =>
                        component.Length > 0
                        && component.All(character => character is >= '0' and <= '9'))
                    && Version.TryParse(value, out var parsed))
                {
                    version = parsed;
                    return true;
                }

                break;
            }
        }

        version = new Version(0, 0, 0);
        return false;
    }

    private static bool IsTrustedReleaseUrl(Uri url)
    {
        return url.Scheme == Uri.UriSchemeHttps
            && url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && url.AbsolutePath.StartsWith(
                "/josecruzchavez/CameraAudioShare/releases/",
                StringComparison.Ordinal);
    }

    private sealed class LatestRelease
    {
        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; init; }

        [JsonPropertyName("body")]
        public string? Body { get; init; }
    }

    private sealed class CheckState
    {
        public DateTimeOffset? LastCheckUtc { get; set; }
    }
}

internal sealed record ReleaseUpdate(string Version, Uri ReleaseUrl);
