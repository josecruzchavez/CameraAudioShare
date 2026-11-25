namespace ShareCameraAudioSender;

public enum VideoResolution
{
    FullHd1080p,
    Hd720p
}

internal static class VideoResolutionInfo
{
    public static (int Width, int Height) GetDimensions(VideoResolution resolution) =>
        resolution switch
        {
            VideoResolution.Hd720p => (1280, 720),
            VideoResolution.FullHd1080p => (1920, 1080),
            _ => throw new ArgumentOutOfRangeException(nameof(resolution), resolution, null)
        };
}
