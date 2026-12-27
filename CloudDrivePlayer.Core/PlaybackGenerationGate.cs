namespace CloudDrivePlayer.Core;

/// <summary>Invalidates stale asynchronous playback work when tracks change or playback closes.</summary>
public sealed class PlaybackGenerationGate
{
    private int generation;
    public int Begin() => Interlocked.Increment(ref generation);
    public bool IsCurrent(int value) => value == Volatile.Read(ref generation);
    public void Invalidate() => Interlocked.Increment(ref generation);
}
