using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CloudDrivePlayer.Core;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace CloudDrivePlayer.App;

/// <summary>Creates an optional SMTC session for an unpackaged WPF window.</summary>
internal static class SystemMediaControlsFactory
{
    /// <summary>Call on the window dispatcher once SourceInitialized has supplied a real HWND.</summary>
    public static ISystemMediaControls Create(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.Dispatcher.VerifyAccess();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return CreateNative(hwnd, window.Dispatcher);

        return new NullSystemMediaControls();
    }

    [SupportedOSPlatform("windows10.0.17763")]
    private static ISystemMediaControls CreateNative(IntPtr hwnd, Dispatcher dispatcher)
    {
        try
        {
            var controls = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            return new WindowsSystemMediaControls(controls, dispatcher);
        }
        catch (Exception ex) when (WindowsSystemMediaControls.IsUnavailable(ex))
        {
            Trace.WriteLine($"Windows media controls unavailable: 0x{ex.HResult:X8}");
            return new NullSystemMediaControls();
        }
    }
}

[SupportedOSPlatform("windows10.0.17763")]
internal sealed class WindowsSystemMediaControls : ISystemMediaControls
{
    private readonly SystemMediaTransportControls controls;
    private readonly Dispatcher dispatcher;
    private bool closed;
    private SystemMediaState? previousState;
    private int metadataRevision;

    internal WindowsSystemMediaControls(SystemMediaTransportControls controls, Dispatcher dispatcher)
    {
        this.controls = controls;
        this.dispatcher = dispatcher;
        controls.IsEnabled = false;
        controls.IsPlayEnabled = true;
        controls.IsPauseEnabled = true;
        controls.IsNextEnabled = true;
        controls.IsPreviousEnabled = true;
        controls.ButtonPressed += OnButtonPressed;
    }

    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;

    /// <summary>Publish from the window dispatcher; pass an empty state to hide the active media session.</summary>
    public void Publish(SystemMediaState state)
    {
        dispatcher.VerifyAccess();
        if (closed || state == previousState) return;

        try
        {
            if (string.IsNullOrEmpty(state.Title) && string.IsNullOrEmpty(state.Artist) &&
                string.IsNullOrEmpty(state.Album) && state.Artwork is null && !state.IsPlaying)
            {
                previousState = null;
                metadataRevision++;
                ClearSession();
                return;
            }

            var oldState = previousState;
            if (oldState is null || oldState.Title != state.Title || oldState.Artist != state.Artist ||
                oldState.Album != state.Album || oldState.Artwork != state.Artwork)
            {
                var updater = controls.DisplayUpdater;
                updater.ClearAll();
                updater.Type = MediaPlaybackType.Music;
                updater.MusicProperties.Title = state.Title;
                updater.MusicProperties.Artist = state.Artist;
                updater.MusicProperties.AlbumTitle = state.Album;
                updater.Update();
                var revision = ++metadataRevision;
                if (state.Artwork is { IsAbsoluteUri: true, IsFile: true, IsUnc: false } artwork)
                    _ = SetArtworkAsync(artwork.LocalPath, revision);
            }

            if (oldState is null) controls.IsEnabled = true;
            if (oldState is null || oldState.IsPlaying != state.IsPlaying)
                controls.PlaybackStatus = state.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (oldState is null || oldState.Position != state.Position || oldState.Duration != state.Duration)
            {
                var duration = state.Duration.GetValueOrDefault();
                var end = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
                var position = state.Position < TimeSpan.Zero ? TimeSpan.Zero : (state.Position > end ? end : state.Position);
                controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
                {
                    StartTime = TimeSpan.Zero,
                    MinSeekTime = TimeSpan.Zero,
                    Position = position,
                    MaxSeekTime = end,
                    EndTime = end
                });
            }
            previousState = state;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            Trace.WriteLine($"Windows media controls disabled: 0x{ex.HResult:X8}");
            Close();
        }
    }

    private async Task SetArtworkAsync(string path, int revision)
    {
        try
        {
            // Accept only cached local cover files; do not pass a remote/WebDAV URL to the shell.
            var file = await StorageFile.GetFileFromPathAsync(path);
            await dispatcher.InvokeAsync(() =>
            {
                if (closed || revision != metadataRevision) return;
                var updater = controls.DisplayUpdater;
                updater.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
                updater.Update();
            });
        }
        catch (Exception ex) when (IsUnavailable(ex) || ex is IOException or ArgumentException or OperationCanceledException)
        {
            // Missing or invalid art never prevents title/transport publication.
            Trace.WriteLine($"Windows media cover unavailable: 0x{ex.HResult:X8}");
        }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        // SMTC invokes handlers on a non-UI thread; never call transport handlers there.
        _ = dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (closed || previousState is null) return;
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: PlayRequested?.Invoke(this, EventArgs.Empty); break;
                case SystemMediaTransportControlsButton.Pause: PauseRequested?.Invoke(this, EventArgs.Empty); break;
                case SystemMediaTransportControlsButton.Next: NextRequested?.Invoke(this, EventArgs.Empty); break;
                case SystemMediaTransportControlsButton.Previous: PreviousRequested?.Invoke(this, EventArgs.Empty); break;
            }
        }));
    }

    public ValueTask DisposeAsync()
    {
        if (dispatcher.CheckAccess())
        {
            Close();
            return ValueTask.CompletedTask;
        }
        return new ValueTask(dispatcher.InvokeAsync(Close).Task);
    }

    private void Close()
    {
        if (closed) return;
        closed = true;
        previousState = null;
        PlayRequested = PauseRequested = NextRequested = PreviousRequested = null;
        TryCloseStep(() => controls.ButtonPressed -= OnButtonPressed);
        TryCloseStep(ClearSession);
    }

    private void ClearSession()
    {
        // Best effort per operation: disabling should still run if the metadata or status write fails.
        TryCloseStep(() => controls.PlaybackStatus = MediaPlaybackStatus.Closed);
        TryCloseStep(() => { controls.DisplayUpdater.ClearAll(); controls.DisplayUpdater.Update(); });
        TryCloseStep(() => controls.IsEnabled = false);
    }

    private static void TryCloseStep(Action action)
    {
        try { action(); }
        catch (Exception ex) when (IsUnavailable(ex)) { Trace.WriteLine($"Windows media controls cleanup: 0x{ex.HResult:X8}"); }
    }

    internal static bool IsUnavailable(Exception ex) => ex is COMException or ExternalException or
        UnauthorizedAccessException or InvalidCastException or InvalidOperationException or NotSupportedException or
        TypeLoadException or MissingMethodException or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException;
}
