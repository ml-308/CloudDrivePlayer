using CloudDrivePlayer.Core;
using System.Windows.Media;

namespace CloudDrivePlayer.App;

/// <summary>WPF's MediaPlayer, kept on its owning dispatcher; no bundled decoder.</summary>
internal sealed class WindowsPlaybackOutput : IPlaybackOutput
{
    private readonly MediaPlayer media = new();
    private TaskCompletionSource? opening;
    private bool disposed;
    public event EventHandler? Ended;
    public event EventHandler<Exception>? Failed;
    public TimeSpan Position => media.Position;
    public TimeSpan? Duration => media.NaturalDuration.HasTimeSpan ? media.NaturalDuration.TimeSpan : null;
    public bool IsPlaying { get; private set; }

    public WindowsPlaybackOutput()
    {
        media.MediaOpened += OnOpened;
        media.MediaEnded += OnEnded;
        media.MediaFailed += OnFailed;
    }

    public async Task OpenAsync(Uri streamUri, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var completion = opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            media.Open(streamUri);
            await completion.Task.WaitAsync(cancellationToken);
        }
        finally { opening = null; }
    }

    public void Play() { if (!disposed && !IsPlaying) { media.Play(); IsPlaying = true; } }
    public void Pause() { if (!disposed && IsPlaying) { media.Pause(); IsPlaying = false; } }
    public void Seek(TimeSpan position) { if (!disposed) media.Position = position; }
    public void SetVolume(double volume) { if (!disposed) media.Volume = Math.Clamp(volume, 0, 1); }

    private void OnOpened(object? sender, EventArgs e) => opening?.TrySetResult();
    private void OnEnded(object? sender, EventArgs e) { IsPlaying = false; Ended?.Invoke(this, EventArgs.Empty); }
    private void OnFailed(object? sender, ExceptionEventArgs e)
    {
        IsPlaying = false;
        var error = e.ErrorException ?? new InvalidOperationException("Windows Media Foundation could not open the stream.");
        if (opening is not null) opening.TrySetException(error);
        else Failed?.Invoke(this, error);
    }

    public ValueTask DisposeAsync()
    {
        if (disposed) return ValueTask.CompletedTask;
        disposed = true;
        IsPlaying = false;
        opening?.TrySetCanceled();
        media.MediaOpened -= OnOpened;
        media.MediaEnded -= OnEnded;
        media.MediaFailed -= OnFailed;
        media.Close();
        return ValueTask.CompletedTask;
    }
}
