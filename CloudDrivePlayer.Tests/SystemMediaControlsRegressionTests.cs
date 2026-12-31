using CloudDrivePlayer.Core;

internal static class SystemMediaControlsRegressionTests
{
    public static Task RunAsync()
    {
        StatePublicationPreservesEveryField();
        IdleStateClearsPublishedState();
        TransportEventsRouteIndividuallyAndUnsubscribeOnDispose();
        NullFallbackNeverRaisesSystemRequests();
        return Task.CompletedTask;
    }

    private static void StatePublicationPreservesEveryField()
    {
        var controls = new RecordingSystemMediaControls();
        var artwork = new Uri("file:///tmp/cover%20art.jpg");
        var state = new SystemMediaState("Track title", "Track artist", "Record name", artwork,
            true, TimeSpan.FromSeconds(17), TimeSpan.FromMinutes(4));

        controls.Publish(state);

        Check(controls.LastPublished is not null, "publish should retain a state");
        var actual = controls.LastPublished!;
        Check(actual.Title == "Track title", "published title should be retained");
        Check(actual.Artist == "Track artist", "published artist should be retained");
        Check(actual.Album == "Record name", "published album should be retained");
        Check(actual.Artwork == artwork, "published artwork URI should be retained without rewriting");
        Check(actual.IsPlaying, "published playback state should be retained");
        Check(actual.Position == TimeSpan.FromSeconds(17), "published position should be retained");
        Check(actual.Duration == TimeSpan.FromMinutes(4), "published duration should be retained");
    }

    private static void IdleStateClearsPublishedState()
    {
        var controls = new RecordingSystemMediaControls();
        controls.Publish(new SystemMediaState("old", "artist", "album", new Uri("file:///tmp/old.jpg"),
            true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)));
        controls.Publish(new SystemMediaState("", "", "", null, false, TimeSpan.Zero, null));

        Check(controls.LastPublished is { Title: "", Artist: "", Album: "", Artwork: null,
            IsPlaying: false, Position: var position, Duration: null } && position == TimeSpan.Zero,
            "idle should replace metadata/artwork and clear playing/position/duration");
    }

    private static void TransportEventsRouteIndividuallyAndUnsubscribeOnDispose()
    {
        var controls = new RecordingSystemMediaControls();
        var requestCounts = new Dictionary<string, int>
        {
            ["play"] = 0, ["pause"] = 0, ["next"] = 0, ["previous"] = 0
        };
        EventHandler play = (_, _) => requestCounts["play"]++;
        EventHandler pause = (_, _) => requestCounts["pause"]++;
        EventHandler next = (_, _) => requestCounts["next"]++;
        EventHandler previous = (_, _) => requestCounts["previous"]++;
        controls.PlayRequested += play;
        controls.PauseRequested += pause;
        controls.NextRequested += next;
        controls.PreviousRequested += previous;

        controls.RequestPlay();
        controls.RequestPause();
        controls.RequestNext();
        controls.RequestPrevious();
        Check(requestCounts["play"] == 1 && requestCounts["pause"] == 1 &&
            requestCounts["next"] == 1 && requestCounts["previous"] == 1,
            "each transport request should raise only its corresponding event");

        controls.PlayRequested -= play;
        controls.PauseRequested -= pause;
        controls.NextRequested -= next;
        controls.PreviousRequested -= previous;
        controls.RequestPlay();
        controls.RequestPause();
        controls.RequestNext();
        controls.RequestPrevious();
        Check(requestCounts.Values.All(static count => count == 1),
            "detaching handlers should prevent later routing to the detached handlers");

        var last = new SystemMediaState("final", "artist", "album", null, false,
            TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(30));
        controls.Publish(last);
        controls.DisposeAsync().GetAwaiter().GetResult();
        Check(controls.LastPublished is null, "dispose should clear the last published session state");
        controls.Publish(new SystemMediaState("after dispose", "", "", null, false, TimeSpan.Zero, null));
        Check(controls.LastPublished is null, "publish after disposal should not restore cleared state");
        controls.RequestPlay();
        controls.RequestPause();
        controls.RequestNext();
        controls.RequestPrevious();
        Check(requestCounts.Values.All(static count => count == 1),
            "dispose should sever transport handlers and suppress later requests");
        controls.DisposeAsync().GetAwaiter().GetResult();
        Check(controls.LastPublished is null, "repeated dispose should keep the state cleared");
    }

    private static void NullFallbackNeverRaisesSystemRequests()
    {
        var controls = new NullSystemMediaControls();
        var requests = 0;
        controls.PlayRequested += (_, _) => requests++;
        controls.PauseRequested += (_, _) => requests++;
        controls.NextRequested += (_, _) => requests++;
        controls.PreviousRequested += (_, _) => requests++;
        controls.Publish(new SystemMediaState("fallback", "artist", "album", null, true,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));
        Check(controls.LastPublished?.Title == "fallback", "no-op fallback should still retain test-visible state");
        controls.DisposeAsync().GetAwaiter().GetResult();
        Check(controls.LastPublished is null, "no-op fallback should clear on disposal");
        Check(requests == 0, "no-op fallback should never invoke transport handlers");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"SMTC regression: {message}");
    }

    private sealed class RecordingSystemMediaControls : ISystemMediaControls
    {
        private EventHandler? playRequested;
        private EventHandler? pauseRequested;
        private EventHandler? nextRequested;
        private EventHandler? previousRequested;
        private bool disposed;

        public event EventHandler? PlayRequested { add => playRequested += value; remove => playRequested -= value; }
        public event EventHandler? PauseRequested { add => pauseRequested += value; remove => pauseRequested -= value; }
        public event EventHandler? NextRequested { add => nextRequested += value; remove => nextRequested -= value; }
        public event EventHandler? PreviousRequested { add => previousRequested += value; remove => previousRequested -= value; }
        public SystemMediaState? LastPublished { get; private set; }

        public void Publish(SystemMediaState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            if (!disposed) LastPublished = state;
        }

        public void RequestPlay() { if (!disposed) playRequested?.Invoke(this, EventArgs.Empty); }
        public void RequestPause() { if (!disposed) pauseRequested?.Invoke(this, EventArgs.Empty); }
        public void RequestNext() { if (!disposed) nextRequested?.Invoke(this, EventArgs.Empty); }
        public void RequestPrevious() { if (!disposed) previousRequested?.Invoke(this, EventArgs.Empty); }

        public ValueTask DisposeAsync()
        {
            if (disposed) return ValueTask.CompletedTask;
            disposed = true;
            LastPublished = null;
            playRequested = pauseRequested = nextRequested = previousRequested = null;
            return ValueTask.CompletedTask;
        }
    }
}
