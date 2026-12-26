namespace CloudDrivePlayer.Core;

public static class AudioFormats
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".m4a", ".aac", ".wav", ".ogg", ".opus" };
    public static bool IsAudio(string name) => Extensions.Contains(Path.GetExtension(name));
    public static bool IsLyrics(string name) => string.Equals(Path.GetExtension(name), ".lrc", StringComparison.OrdinalIgnoreCase);
}
