using System.Diagnostics;
using System.IO;
using System.Security;

namespace ShareCameraAudioSender;

internal static class UpdateCheckLog
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GDW",
        "ShareCameraAudio",
        "logs",
        "updates.log");

    public static void Write(string message, Exception? exception = null)
    {
        var entry = $"{DateTimeOffset.Now:O} {message}";
        if (exception is not null)
        {
            entry += $" | {exception.GetType().Name}: {exception.Message}";
        }

        try
        {
            var directory = Path.GetDirectoryName(LogPath)
                ?? throw new InvalidOperationException("No se pudo determinar la carpeta del registro.");
            Directory.CreateDirectory(directory);
            File.AppendAllText(LogPath, entry + Environment.NewLine);
        }
        catch (Exception loggingException) when (
            loggingException is IOException or UnauthorizedAccessException or SecurityException
                or InvalidOperationException)
        {
            Trace.TraceError("No se pudo escribir el registro de actualizaciones: {0}", loggingException);
        }
    }
}
