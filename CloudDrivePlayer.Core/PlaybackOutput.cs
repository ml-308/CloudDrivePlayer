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

/// <summary>Cross-platform boundary for system media transport controls. Windows implementations may bridge SMTC; tests use a deterministic mock.</summary>
public interface ISystemMediaControls : IAsyncDisposable
{
    event EventHandler? PlayRequested;
    event EventHandler? PauseRequested;
    event EventHandler? NextRequested;
    event EventHandler? PreviousRequested;
    void Publish(SystemMediaState state);
}

public sealed record SystemMediaState(string Title, string Artist, string Album, Uri? Artwork, bool IsPlaying, TimeSpan Position, TimeSpan? Duration);

/// <summary>No-op/mockable default. Native SMTC requires a Windows adapter and is intentionally not claimed here.</summary>
public sealed class NullSystemMediaControls : ISystemMediaControls
{
    public event EventHandler? PlayRequested { add { } remove { } }
    public event EventHandler? PauseRequested { add { } remove { } }
    public event EventHandler? NextRequested { add { } remove { } }
    public event EventHandler? PreviousRequested { add { } remove { } }
    public SystemMediaState? LastPublished { get; private set; }
    public void Publish(SystemMediaState state) => LastPublished = state;
    public ValueTask DisposeAsync() { LastPublished = null; return ValueTask.CompletedTask; }
}

public enum PlaybackBackendCapability { WindowsMediaFoundation, ExternalRangeDecoder }

public sealed record PlaybackBackendInfo(string Name, IReadOnlySet<string> ReliableExtensions, bool RequiresBundledRuntime)
{
    public static PlaybackBackendInfo WindowsDefault { get; } = new("Windows Media Foundation", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".wma" }, false);
}
