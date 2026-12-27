namespace CloudDrivePlayer.Core;

/// <summary>Portable contract for a decoder/output which consumes a seekable remote Range stream.</summary>
public interface IPlaybackOutput : IAsyncDisposable
{
    event EventHandler? Ended;
    event EventHandler<Exception>? Failed;
    TimeSpan Position { get; }
    TimeSpan? Duration { get; }
    bool IsPlaying { get; }
    Task OpenAsync(Uri streamUri, CancellationToken cancellationToken = default);
    void Play();
    void Pause();
    void Seek(TimeSpan position);
    void SetVolume(double volume);
}

/// <summary>Optional network-output contract; implementations must bind loopback only and be lazy.</summary>
public interface ILocalRangeOutput : IAsyncDisposable
{
    bool IsEnabled { get; }
    Task<Uri> StartAsync(Uri source, CancellationToken cancellationToken = default);
}

public enum PlaybackBackendCapability { WindowsMediaFoundation, ExternalRangeDecoder }

public sealed record PlaybackBackendInfo(string Name, IReadOnlySet<string> ReliableExtensions, bool RequiresBundledRuntime)
{
    public static PlaybackBackendInfo WindowsDefault { get; } = new("Windows Media Foundation", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".wma" }, false);
}
