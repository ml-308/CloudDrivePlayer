using CloudDrivePlayer.Core;
using System.IO;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CloudDrivePlayer.App;

public partial class MainWindow : Window
{
    private const string CurrentVersion = "0.1.6";
    private readonly string statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudDrivePlayer", "settings.json");
    private readonly ObservableCollection<TrackRow> allTracks = new();
    private readonly ObservableCollection<TrackRow> visibleTracks = new();
    private readonly DispatcherTimer playbackTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private AppSettings settings = new();
    private LibraryStore? store;
    private WebDavClient? dav;
    private StreamProxy? privateTransport;
    private StreamProxy? localOutput;
    private readonly DpapiSecretStore secrets = new();
    private readonly LyricsCache lyricsCache = new();
    private IPlaybackOutput? player;
    private ISystemMediaControls mediaControls = new NullSystemMediaControls();
    private readonly PlaybackQueue queue = new();
    private readonly HashSet<string> playedShuffleIds = new(StringComparer.Ordinal);
    private TrackRow[] queuedTracks = [];
    private CancellationTokenSource? playbackRequest;
    private CancellationTokenSource? lyricsRequest;
    private Uri? currentArtwork;
    private bool playOnOpen;
    private bool openingTrack;
    private bool updatingPosition;
    private bool shuttingDown;
    private CancellationTokenSource? scanRequest;
    private bool applyingSettings;
    private bool syncing;
    private long lastMediaPublish;
    private enum RepeatMode { Off, All, One }
    private RepeatMode repeatMode;
    private TrackRow? current;
    private List<LrcLine> lyrics = new();
    private string viewMode = "all";
    private bool shuffled;
    private bool draggingPosition;
    private bool checkingUpdates;
    private HwndSource? themeMessageSource;
    private DispatcherOperation? pendingThemeRefresh;
    private readonly SemaphoreSlim coverReadGate = new(1, 1);
    private Color? coverAccent;
    private int lastLyricIndex = -1;
    private readonly PlaybackGenerationGate playbackGeneration = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        TrackGrid.ItemsSource = visibleTracks;
        playbackTimer.Tick += PlaybackTimer_Tick;
        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        UpdateTransportButtons();
        UpdateTimeline();
    }

    private string T(string text) => Localization.Translate(text, settings.Language);

    private void ApplyLanguage()
    {
        RefreshList();
        Localization.Apply(this, settings.Language);
        RefreshLibraryStats();
        UpdateTransportButtons();
    }

    private void FitToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        var maximumWidth = Math.Max(720, workArea.Width - 16);
        var maximumHeight = Math.Max(480, workArea.Height - 16);
        MinWidth = Math.Min(MinWidth, maximumWidth);
        MinHeight = Math.Min(MinHeight, maximumHeight);
        Width = Math.Min(Width, maximumWidth);
        Height = Math.Min(Height, maximumHeight);
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        FitToWorkArea();
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        settings = await new SettingsStore(statePath).LoadAsync();
        settings.Language = string.Equals(settings.Language, "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : "zh-CN";
        NormalizeStoragePaths();
        ApplyTheme();
        EnsureDirectories();
        store = new LibraryStore(settings.DatabasePath);
        foreach (var track in await store.LoadAsync()) allTracks.Add(new TrackRow(track));
        RefreshList();
        RefreshLibraryStats();
        if (!string.IsNullOrWhiteSpace(settings.ServerUrl))
        {
            ConnectionText.Text = $"{settings.ServerUrl}{Environment.NewLine}{settings.RootPath}";
            _ = SynchronizeAsync(false);
        }
        ApplyLanguage();
        if (settings.CheckUpdates) _ = DelayedUpdateCheckAsync();
    }

    private void NormalizeStoragePaths()
    {
        var root = Path.GetDirectoryName(statePath)!;
        string Absolute(string path) => Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(root, path));
        settings.DataDirectory = Absolute(settings.DataDirectory);
        settings.DatabasePath = Absolute(settings.DatabasePath);
        settings.CacheDirectory = Absolute(settings.CacheDirectory);
        settings.LogDirectory = Absolute(settings.LogDirectory);
        settings.TempDirectory = Absolute(settings.TempDirectory);
        settings.CoverCacheDirectory = Absolute(settings.CoverCacheDirectory);
        settings.LyricsCacheDirectory = Absolute(settings.LyricsCacheDirectory);
        settings.DownloadBufferDirectory = Absolute(settings.DownloadBufferDirectory);
        settings.ManifestCachePath = Absolute(settings.ManifestCachePath);
        settings.SecretFile = Absolute(settings.SecretFile);
    }

    private void EnsureDirectories()
    {
        foreach (var directory in new[] { settings.DataDirectory, settings.CacheDirectory, settings.LogDirectory, settings.TempDirectory, settings.CoverCacheDirectory, settings.LyricsCacheDirectory, settings.DownloadBufferDirectory })
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(Path.GetFullPath(directory));
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e) => await OpenSettingsAsync(true);
    private async void SettingsButton_Click(object sender, RoutedEventArgs e) => await OpenSettingsAsync(false);

    private async Task OpenSettingsAsync(bool focusConnection)
    {
        if (syncing || applyingSettings || shuttingDown) return;
        var savedPassword = "";
        try
        {
            var secretPath = GetSecretPath(settings);
            if (File.Exists(secretPath)) savedPassword = secrets.Load(secretPath);
        }
        catch { }
        var dialog = new SettingsWindow(settings, focusConnection, CheckUpdatesForSettingsAsync, Path.GetDirectoryName(statePath)!, value => StatusText.Text = value, savedPassword) { Owner = this };
        if (syncing || applyingSettings || shuttingDown || dialog.ShowDialog() != true) return;
        applyingSettings = true;
        var updated = dialog.Result;
        try
        {
            var migrations = new (string Source, string Destination, bool IsDirectory)[]
            {
                (settings.DatabasePath, updated.DatabasePath, false),
                (settings.CacheDirectory, updated.CacheDirectory, true),
                (settings.LogDirectory, updated.LogDirectory, true),
                (settings.TempDirectory, updated.TempDirectory, true),
                (settings.CoverCacheDirectory, updated.CoverCacheDirectory, true),
                (settings.LyricsCacheDirectory, updated.LyricsCacheDirectory, true),
                (settings.DownloadBufferDirectory, updated.DownloadBufferDirectory, true),
                (settings.ManifestCachePath, updated.ManifestCachePath, false),
                (settings.SecretFile, updated.SecretFile, false)
            };
            // Quiesce the catalog's WAL before its database file is copied. LibraryStore serializes its own operations; settings is only offered while a scan is idle.
            await store!.CheckpointAsync();
            var progress = new Progress<double>(value => dialog.ReportMigration($"正在迁移… {value:P0}"));
            await StorageMigrationBatch.MigrateAsync(migrations, progress, commit: async token =>
            {
                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(dialog.Password)) secrets.Save(updated.SecretFile, dialog.Password);
                await new SettingsStore(statePath).SaveAsync(updated);
            });
            settings = updated;
            EnsureDirectories();
            store = new LibraryStore(settings.DatabasePath);
            ConnectButton.Content = string.IsNullOrWhiteSpace(settings.ServerUrl) ? T("连接") : T("已配置");
            ConnectionText.Text = string.IsNullOrWhiteSpace(settings.ServerUrl) ? T("尚未连接") : $"{settings.ServerUrl}{Environment.NewLine}{settings.RootPath}";
            ApplyTheme();
            ApplyLanguage();
            await ResetPlaybackAsync();
            if (localOutput is not null) { await localOutput.DisposeAsync(); localOutput = null; }
            if (dav is not null) { dav.Dispose(); dav = null; }
            if (dialog.TestConnection) await TestConnectionAsync();
            Toast(T("设置已保存；路径已校验迁移，旧数据仍保留。 "));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"{T("保存或迁移未完成，原设置保持不变。")}{Environment.NewLine}{Environment.NewLine}{ex.Message}", T("设置未更改"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { applyingSettings = false; }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e) => await SynchronizeAsync(true);
    private async void UpdateCheckButton_Click(object sender, RoutedEventArgs e) => await CheckUpdatesManuallyAsync();

    private async Task SynchronizeAsync(bool showFailure)
    {
        if (syncing || applyingSettings || shuttingDown || !await EnsureClientAsync() || syncing || applyingSettings || shuttingDown) return;
        using var request = new CancellationTokenSource();
        scanRequest = request;
        syncing = true;
        ScanButton.IsEnabled = false;
        StatusText.Text = T("正在同步…");
        try
        {
            var previous = allTracks.Select(row => row.Track).ToArray();
            var scanner = new LibraryScanner(dav!, settings.ScanConcurrency, settings.ExcludedDirectories, settings.CoverCacheDirectory, settings.MaxCoverBytes);
            var progress = new Progress<string>(message => StatusText.Text = message.StartsWith("读取目录 ", StringComparison.Ordinal) ? $"{T("读取目录 ")}{message[5..]}" : message);
            var result = await scanner.ScanAsync(previous, progress, request.Token);
            request.Token.ThrowIfCancellationRequested();
            var favoriteAndRecent = allTracks.ToDictionary(row => row.Track.Id, row => row.Track);
            allTracks.Clear();
            foreach (var track in result.Tracks)
            {
                if (favoriteAndRecent.TryGetValue(track.Id, out var old)) allTracks.Add(new TrackRow(track with { IsFavorite = old.IsFavorite, LastPlayed = old.LastPlayed }));
                else allTracks.Add(new TrackRow(track));
            }
            await store!.SaveAsync(allTracks.Select(row => row.Track));
            RefreshList();
            RefreshLibraryStats();
            StatusText.Text = $"{T("已同步")} {result.Snapshot.Total} · {T("更新")} {result.Snapshot.NewOrChanged} · {result.Snapshot.Elapsed.TotalSeconds:0.0}s";
            HeroSubtitle.Text = result.Snapshot.Total == 0 ? T("指定目录中没有受支持的音频文件。") : $"{result.Snapshot.Total:N0} {T("首曲目已就绪，只读取音频头部与匹配歌词。")}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StatusText.Text = T("同步失败");
            if (showFailure) MessageBox.Show(this, ex.Message, T("WebDAV 同步失败"), MessageBoxButton.OK, MessageBoxImage.Warning);
            else HeroSubtitle.Text = T("曲库同步暂不可用，可稍后手动重试。");
        }
        finally { if (ReferenceEquals(scanRequest, request)) scanRequest = null; syncing = false; ScanButton.IsEnabled = true; }
    }

    private async Task<bool> EnsureClientAsync()
    {
        if (string.IsNullOrWhiteSpace(settings.ServerUrl)) { await OpenSettingsAsync(true); }
        if (string.IsNullOrWhiteSpace(settings.ServerUrl)) return false;
        if (dav is not null) return true;
        try
        {
            var password = File.Exists(GetSecretPath(settings)) ? secrets.Load(GetSecretPath(settings)) : "";
            dav = new WebDavClient(settings, password);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, T("连接配置无效"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }

    private async Task TestConnectionAsync()
    {
        try
        {
            if (!await EnsureClientAsync()) return;
            StatusText.Text = await dav!.TestConnectionAsync() ? T("WebDAV 连接成功") : T("连接已建立，目录为空");
            Toast(StatusText.Text);
        }
        catch (Exception ex) { StatusText.Text = T("连接失败"); MessageBox.Show(this, ex.Message, T("连接测试失败"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static string GetSecretPath(AppSettings value) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(value.SecretFile))!, Path.GetFileName(value.SecretFile));

    private void TrackGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TrackGrid.SelectedItem is TrackRow row) _ = PlayAsync(row);
    }

    private async Task PlayAsync(TrackRow row, bool keepQueue = false)
    {
        if (shuttingDown || applyingSettings || !await EnsureClientAsync() || shuttingDown || applyingSettings) return;
        var retire = ResetPlaybackAsync();
        var generation = playbackGeneration.Begin();
        using var request = new CancellationTokenSource();
        playbackRequest = request;
        var token = request.Token;
        if (!keepQueue)
        {
            playedShuffleIds.Clear();
            queuedTracks = visibleTracks.ToArray();
            if (!queuedTracks.Any(track => track.Id == row.Id)) queuedTracks = [row];
            queue.SetTracks(queuedTracks.Select(track => track.Id), row.Id);
        }
        queue.Select(row.Id);
        playedShuffleIds.Add(row.Id);
        current = row;
        openingTrack = true;
        playOnOpen = true;
        UpdateTransportButtons();
        NowTitle.Text = BarTitle.Text = row.Title;
        NowArtist.Text = BarArtist.Text = row.Artist;
        NowAlbum.Text = row.Album;
        TrackGrid.SelectedItem = visibleTracks.FirstOrDefault(track => track.Id == row.Id);
        if (TrackGrid.SelectedItem is not null) TrackGrid.ScrollIntoView(TrackGrid.SelectedItem);
        StreamStatus.Text = T("正在打开 Range 流");
        RefreshCoverTheme(row.Track.CoverCacheKey, generation);
        PublishMediaState();

        try
        {
            await retire;
            if (!playbackGeneration.IsCurrent(generation)) return;
            var output = new WindowsPlaybackOutput();
            player = output;
            output.Ended += PlaybackEnded;
            output.Failed += PlaybackFailed;
            output.SetVolume(VolumeSlider.Value);
            privateTransport = CreateRangeProxy(0);
            await privateTransport.StartAsync();
            if (!playbackGeneration.IsCurrent(generation)) return;
            var stream = privateTransport.StreamUri(row.Id, dav!.ResolveHref(row.Track.Url), row.Track.Size);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 180)));
            await output.OpenAsync(stream, deadline.Token);
            if (!playbackGeneration.IsCurrent(generation)) return;
            openingTrack = false;
            if (playOnOpen) output.Play();
            UpdateTransportButtons();
            UpdateTimeline();
            StreamStatus.Text = T("正在从 WebDAV 流式播放");
            playbackTimer.Start();
            PublishMediaState();
            _ = LoadLyricsAsync(row, generation);
            var trackedRow = allTracks.FirstOrDefault(track => track.Id == row.Id) ?? row;
            trackedRow.Track = trackedRow.Track with { LastPlayed = DateTimeOffset.UtcNow };
            try { await PersistLibraryAsync(); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (playbackGeneration.IsCurrent(generation)) { await ShowPlaybackFailureAsync(ex); }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { if (ReferenceEquals(playbackRequest, request)) playbackRequest = null; }
    }

    private StreamProxy CreateRangeProxy(int port) => new(dav!, port, settings.RetryCount,
        TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 180)));

    private async Task ResetPlaybackAsync(bool keepCurrent = false)
    {
        playbackGeneration.Invalidate();
        playbackRequest?.Cancel();
        lyricsRequest?.Cancel();
        playbackTimer.Stop();
        var old = player;
        player = null;
        var transport = privateTransport;
        privateTransport = null;
        openingTrack = playOnOpen = draggingPosition = false;
        SetLyrics([]);
        RefreshCoverTheme(null, 0);
        if (!keepCurrent) current = null;
        if (!keepCurrent)
        {
            NowTitle.Text = T("选择一首曲目"); NowArtist.Text = T("云端音乐等待播放"); NowAlbum.Text = "";
            BarTitle.Text = "CloudDrive Player"; BarArtist.Text = T("流式聆听你的云端曲库");
            StreamStatus.Text = T("准备流式播放");
        }
        UpdateTransportButtons();
        UpdateTimeline();
        PublishMediaState();
        if (old is not null)
        {
            old.Ended -= PlaybackEnded;
            old.Failed -= PlaybackFailed;
            await old.DisposeAsync();
        }
        if (transport is not null) await transport.DisposeAsync();
    }

    private async Task LoadLyricsAsync(TrackRow row, int generation)
    {
        if (row.Track.LyricsUrl is not string url || dav is not { } client) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 180)));
        lyricsRequest = request;
        try
        {
            var text = await lyricsCache.GetOrFetchAsync(url, row.Track.LyricsETag, row.Track.LyricsLastModified,
                settings.LyricsCacheDirectory, () => client.ReadLyricsAsync(client.ResolveHref(url), request.Token), request.Token);
            if (text is not null && playbackGeneration.IsCurrent(generation) && !request.IsCancellationRequested)
                SetLyrics(LrcParser.Parse(text).ToList());
        }
        catch (OperationCanceledException) { }
        catch when (playbackGeneration.IsCurrent(generation) && !request.IsCancellationRequested) { LyricsEmpty.Text = T("歌词暂不可用"); }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { if (ReferenceEquals(lyricsRequest, request)) lyricsRequest = null; }
    }

    private async void PlaybackEnded(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, player) || shuttingDown) return;
        if (repeatMode == RepeatMode.One && current is { } row) await PlayAsync(row, keepQueue: true);
        else if (!await MoveTrackAsync(next: true, wrap: repeatMode == RepeatMode.All)) await ResetPlaybackAsync();
    }

    private async void PlaybackFailed(object? sender, Exception error)
    {
        if (ReferenceEquals(sender, player) && !shuttingDown) await ShowPlaybackFailureAsync(error);
    }

    private async Task ShowPlaybackFailureAsync(Exception error)
    {
        Debug.WriteLine(error);
        var retire = ResetPlaybackAsync(keepCurrent: true);
        StreamStatus.Text = T("播放失败 · 可重试");
        Toast(T("无法打开音频；请重试或检查连接、Range 支持与 Windows 解码器。"));
        await retire;
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        UpdateTimeline();
        if (Environment.TickCount64 - lastMediaPublish >= 1000) PublishMediaState();
    }

    private TimeSpan? CurrentDuration => player?.Duration ?? (current?.Track.DurationMilliseconds is > 0 and var duration ? TimeSpan.FromMilliseconds(duration) : null);

    private void UpdateTimeline()
    {
        var duration = CurrentDuration;
        var position = player?.Position ?? TimeSpan.Zero;
        if (!draggingPosition)
        {
            updatingPosition = true;
            try
            {
                PositionSlider.Maximum = duration?.TotalSeconds ?? 1;
                PositionSlider.Value = Math.Clamp(position.TotalSeconds, 0, PositionSlider.Maximum);
                PositionText.Text = FormatTime(position);
            }
            finally { updatingPosition = false; }
        }
        PositionSlider.IsEnabled = player is not null && !openingTrack && duration is not null;
        DurationText.Text = duration is { } end ? FormatTime(end) : "—";
        var lo = 0;
        var hi = lyrics.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (lyrics[mid].TimeMilliseconds <= position.TotalMilliseconds) lo = mid + 1; else hi = mid;
        }
        var active = lo - 1;
        if (lastLyricIndex == active) return;
        lastLyricIndex = active;
        LyricsList.SelectedIndex = active;
        if (active >= 0) LyricsList.ScrollIntoView(lyrics[active]);
    }

    private void SetLyrics(List<LrcLine> lines)
    {
        lyrics = lines;
        lastLyricIndex = -1;
        LyricsList.ItemsSource = lines;
        LyricsList.SelectedIndex = -1;
        LyricsEmpty.Text = T("歌词会在这里\n轻轻浮现");
        LyricsEmpty.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimeline();
    }

    private static string FormatTime(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (player?.IsPlaying == true || (openingTrack && playOnOpen)) PauseRequested(this, EventArgs.Empty);
        else PlayRequested(this, EventArgs.Empty);
    }

    private async void PlayRequested(object? sender, EventArgs e)
    {
        if (shuttingDown || applyingSettings) return;
        if (openingTrack) playOnOpen = true;
        else if (player is { } output) output.Play();
        else if ((current ?? TrackGrid.SelectedItem as TrackRow ?? visibleTracks.FirstOrDefault()) is { } row) { await PlayAsync(row); return; }
        UpdateTransportButtons();
        PublishMediaState();
    }

    private void PauseRequested(object? sender, EventArgs e)
    {
        if (openingTrack) playOnOpen = false;
        else player?.Pause();
        UpdateTransportButtons();
        PublishMediaState();
    }

    private void NextRequested(object? sender, EventArgs e) => _ = MoveTrackAsync(next: true, wrap: true);
    private void PreviousRequested(object? sender, EventArgs e) => _ = MoveTrackAsync(next: false, wrap: false);
    private void PreviousButton_Click(object sender, RoutedEventArgs e) => PreviousRequested(sender, e);
    private void NextButton_Click(object sender, RoutedEventArgs e) => NextRequested(sender, e);

    private async Task<bool> MoveTrackAsync(bool next, bool wrap)
    {
        if (shuttingDown || applyingSettings) return false;
        if (current is null || queuedTracks.Length == 0)
        {
            if (visibleTracks.FirstOrDefault() is not { } first) return false;
            await PlayAsync(first);
            return true;
        }
        if (!next && !wrap && !shuffled && queue.CurrentId == queuedTracks[0].Id) return false;
        if (next && !wrap && !shuffled && queue.CurrentId == queuedTracks[^1].Id) return false;
        string? id;
        if (next && shuffled)
        {
            var remaining = queuedTracks.Where(track => !playedShuffleIds.Contains(track.Id)).ToArray();
            if (remaining.Length == 0)
            {
                if (!wrap) return false;
                playedShuffleIds.Clear();
                remaining = queuedTracks.Where(track => track.Id != current.Id).ToArray();
                if (remaining.Length == 0) remaining = queuedTracks;
                else playedShuffleIds.Add(current.Id);
            }
            id = remaining[Random.Shared.Next(remaining.Length)].Id;
        }
        else id = next ? queue.MoveNext(repeatCurrent: false, shuffle: false) : queue.MovePrevious();
        if (queuedTracks.FirstOrDefault(track => track.Id == id) is not { } row) return false;
        await PlayAsync(row, keepQueue: true);
        return true;
    }

    private void UpdateTransportButtons()
    {
        var playing = player?.IsPlaying == true || (openingTrack && playOnOpen);
        PlayPauseButton.Content = playing ? "Ⅱ" : "▶";
        System.Windows.Automation.AutomationProperties.SetName(PlayPauseButton, T(playing ? "暂停" : "播放"));
        RepeatButton.SetResourceReference(Control.ForegroundProperty, repeatMode == RepeatMode.Off ? "ThemeMuted" : "ThemeAccent");
        RepeatButton.Content = repeatMode == RepeatMode.One ? "↻¹" : "↻";
        var repeatLabel = T(repeatMode switch { RepeatMode.One => "已开启单曲循环", RepeatMode.All => "已开启列表循环", _ => "已关闭循环" });
        RepeatButton.ToolTip = repeatLabel;
        System.Windows.Automation.AutomationProperties.SetName(RepeatButton, repeatLabel);
        ShuffleButton.SetResourceReference(Control.ForegroundProperty, shuffled ? "ThemeAccent" : "ThemeMuted");
        var shuffleLabel = T(shuffled ? "已开启随机播放" : "已关闭随机播放");
        ShuffleButton.ToolTip = shuffleLabel;
        System.Windows.Automation.AutomationProperties.SetName(ShuffleButton, shuffleLabel);
    }

    private void Seek(double seconds)
    {
        if (openingTrack || player is not { } output || CurrentDuration is not { } end) return;
        output.Seek(TimeSpan.FromSeconds(Math.Clamp(seconds, 0, end.TotalSeconds)));
        UpdateTimeline();
        PublishMediaState();
    }

    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingPosition || !IsLoaded) return;
        if (draggingPosition) PositionText.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue));
        else Seek(e.NewValue);
    }
    private void PositionSlider_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => draggingPosition = true;
    private void PositionSlider_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) { draggingPosition = false; if (!e.Canceled) Seek(PositionSlider.Value); }
    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => player?.SetVolume(e.NewValue);
    private void RepeatButton_Click(object sender, RoutedEventArgs e) { repeatMode = (RepeatMode)(((int)repeatMode + 1) % 3); UpdateTransportButtons(); }
    private void ShuffleButton_Click(object sender, RoutedEventArgs e) { shuffled = !shuffled; UpdateTransportButtons(); }
    private void TrackGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (TrackGrid.SelectedItem is not TrackRow row) return;
        if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
        {
            ShowTrackMenu(TrackGrid, row, trackList: true);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter || Keyboard.FocusedElement is Button) return;
        e.Handled = true;
        _ = PlayAsync(row);
    }
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space when Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ButtonBase or Slider or ComboBox):
            case Key.MediaPlayPause: PlayPauseButton_Click(this, e); break;
            case Key.MediaNextTrack: NextRequested(this, e); break;
            case Key.MediaPreviousTrack: PreviousRequested(this, e); break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control: SearchBox.Focus(); SearchBox.SelectAll(); break;
            case Key.Escape when openingTrack: _ = ResetPlaybackAsync(); break;
            default: return;
        }
        e.Handled = true;
    }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && allTracks.FirstOrDefault(track => track.Id == id) is { } row)
            await ToggleFavoriteAsync(row);
    }

    private async void BarFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (current is { } row) await ToggleFavoriteAsync(row);
    }

    private async Task ToggleFavoriteAsync(TrackRow row)
    {
        if (applyingSettings || shuttingDown) return;
        var savedRow = allTracks.FirstOrDefault(track => track.Id == row.Id) ?? row;
        savedRow.Track = savedRow.Track with { IsFavorite = !savedRow.Track.IsFavorite };
        row.Track = row.Track with { IsFavorite = savedRow.Track.IsFavorite };
        try { await PersistLibraryAsync(); Toast(T(savedRow.Track.IsFavorite ? "已加入收藏" : "已取消收藏")); }
        catch (Exception ex) { Debug.WriteLine(ex); Toast(T("无法保存收藏。")); }
    }

    private void RefreshList()
    {
        IEnumerable<TrackRow> rows = allTracks;
        if (viewMode == "favorites") rows = rows.Where(row => row.Track.IsFavorite);
        else if (viewMode == "recent") rows = rows.Where(row => row.Track.LastPlayed is not null).OrderByDescending(row => row.Track.LastPlayed);
        else if (viewMode == "albums") rows = rows.OrderBy(row => row.Track.Album).ThenBy(row => row.Track.Title);
        else if (viewMode == "folders") rows = rows.OrderBy(row => row.Track.RelativePath);
        var query = SearchBox?.Text?.Trim();
        if (!string.IsNullOrEmpty(query)) rows = rows.Where(row => (row.Track.Title + " " + row.Track.Artist + " " + row.Track.Album + " " + row.Track.RelativePath).Contains(query, StringComparison.CurrentCultureIgnoreCase));
        var selectedId = (TrackGrid.SelectedItem as TrackRow)?.Id ?? current?.Id;
        visibleTracks.Clear();
        var displayIndex = 1;
        foreach (var row in rows) { row.DisplayIndex = displayIndex++; visibleTracks.Add(row); }
        TrackGrid.Items.Refresh();
        TrackGrid.SelectedItem = visibleTracks.FirstOrDefault(track => track.Id == selectedId);
        EmptyTitle.Text = T(!string.IsNullOrEmpty(query) ? "没有匹配的曲目" : allTracks.Count > 0 ? "此列表暂无曲目" : "还没有曲目");
        EmptySubtitle.Text = T(!string.IsNullOrEmpty(query) ? "试试其他搜索关键词。" : allTracks.Count > 0 ? "切换到所有音乐以查看曲库。" : "连接 WebDAV 并同步音乐目录。");
        EmptyState.Visibility = visibleTracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TrackGrid.Visibility = visibleTracks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (viewMode == "all") { ListTitle.Text = T("所有曲目"); PageTitle.Text = T("云端音乐库"); }
        else if (viewMode == "favorites") { ListTitle.Text = T("你的收藏"); PageTitle.Text = T("Favorites"); }
        else if (viewMode == "recent") { ListTitle.Text = T("最近播放"); PageTitle.Text = T("Recently played"); }
        else if (viewMode == "albums") { ListTitle.Text = T("按专辑排序"); PageTitle.Text = T("Albums"); }
        else { ListTitle.Text = T("按文件夹浏览"); PageTitle.Text = T("Folders"); }
    }

    private void RefreshLibraryStats() { LibraryCountText.Text = $"{allTracks.Count:N0} {T("首歌曲")}"; }
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) RefreshList(); }
    private void LibraryButton_Click(object sender, RoutedEventArgs e) { viewMode = "all"; RefreshList(); }
    private void FavoritesButton_Click(object sender, RoutedEventArgs e) { viewMode = "favorites"; RefreshList(); }
    private void RecentButton_Click(object sender, RoutedEventArgs e) { viewMode = "recent"; RefreshList(); }
    private void AlbumsButton_Click(object sender, RoutedEventArgs e) { viewMode = "albums"; RefreshList(); }
    private void FoldersButton_Click(object sender, RoutedEventArgs e) { viewMode = "folders"; RefreshList(); }
    private async void HeroPlayButton_Click(object sender, RoutedEventArgs e) { if (current is not null) PlayPauseButton_Click(sender, e); else if (visibleTracks.Count > 0) await PlayAsync(visibleTracks[0]); }
    private async Task PersistLibraryAsync() { if (store is not null) await store.SaveAsync(allTracks.Select(row => row.Track)); RefreshList(); }

    private void ChooseLyricsButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "LRC 歌词 (*.lrc)|*.lrc|所有文件 (*.*)|*.*" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            using var file = File.OpenRead(picker.FileName);
            if (file.Length > 2_000_000) throw new InvalidDataException(T("歌词文件过大。"));
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            lyricsRequest?.Cancel();
            SetLyrics(LrcParser.Parse(LrcParser.Decode(bytes)).ToList());
            Toast($"{T("已载入")} {lyrics.Count} {T("行歌词")}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Toast(error.Message); }
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && current is { } row) ShowTrackMenu(button, row, trackList: false);
    }

    private void ShowTrackMenu(FrameworkElement target, TrackRow row, bool trackList)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        menu.SetResourceReference(Control.BackgroundProperty, "ThemeSurface");
        menu.SetResourceReference(Control.ForegroundProperty, "ThemeText");
        void Add(string label, Action execute)
        {
            var item = new MenuItem { Header = T(label) };
            item.Click += (_, _) => execute();
            menu.Items.Add(item);
        }
        if (trackList) Add("播放", () => _ = PlayAsync(row));
        else Add("停止播放", () => _ = ResetPlaybackAsync());
        Add("收藏 / 取消收藏", () => _ = ToggleFavoriteAsync(row));
        Add("曲目信息", () => MessageBox.Show(this, row.Track.RelativePath, T("曲目信息"), MessageBoxButton.OK, MessageBoxImage.Information));
        if (settings.EnableLocalRangeOutput) Add("复制本机流地址", () => _ = CopyLocalStreamAsync(row));
        menu.IsOpen = true;
    }

    private void TrackGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(TrackGrid, source) is DataGridRow clicked)
            TrackGrid.SelectedItem = clicked.Item;
        if (TrackGrid.SelectedItem is TrackRow row) ShowTrackMenu(TrackGrid, row, trackList: true);
        e.Handled = true;
    }

    private async Task CopyLocalStreamAsync(TrackRow row)
    {
        if (shuttingDown || applyingSettings || !settings.EnableLocalRangeOutput || !await EnsureClientAsync()) return;
        if (shuttingDown || applyingSettings || !settings.EnableLocalRangeOutput) return;
        try
        {
            localOutput ??= CreateRangeProxy(settings.LocalRangePort);
            await localOutput.StartAsync();
            Clipboard.SetText(localOutput.StreamUri(row.Id, dav!.ResolveHref(row.Track.Url), row.Track.Size).AbsoluteUri);
            Toast(T("已复制本机流地址；请勿分享。"));
        }
        catch (Exception ex) { Debug.WriteLine(ex); Toast(T("无法启动本机流输出；请检查端口。")); }
    }

    private async Task DelayedUpdateCheckAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (!settings.CheckUpdates) return;
        if (settings.UpdateReminderAfter is not null && DateTimeOffset.UtcNow < settings.UpdateReminderAfter.Value) return;
        if (settings.LastUpdateCheck is not null && DateTimeOffset.UtcNow - settings.LastUpdateCheck.Value < TimeSpan.FromHours(Math.Clamp(settings.UpdateFrequencyHours, 1, 720))) return;
        settings.UpdateReminderAfter = null;
        settings.LastUpdateCheck = DateTimeOffset.UtcNow;
        var manifest = await new UpdateService().CheckAsync(settings, CurrentVersion, false);
        await SaveSettingsAsync();
        if (manifest is not null) Dispatcher.Invoke(() => ShowUpdate(manifest));
    }

    private async Task CheckUpdatesForSettingsAsync(AppSettings candidate)
    {
        var manifest = await new UpdateService().CheckAsync(candidate, CurrentVersion, true);
        if (manifest is null) MessageBox.Show(this, "当前已是最新版本，或更新清单未通过安全校验。", "检查完成", MessageBoxButton.OK, MessageBoxImage.Information);
        else ShowUpdate(manifest);
    }

    private async Task CheckUpdatesManuallyAsync()
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        UpdateCheckButton.IsEnabled = false;
        UpdateCheckButton.Content = T("正在检查更新…");
        try
        {
            StatusText.Text = T("正在检查更新…");
            var manifest = await new UpdateService().CheckAsync(settings, CurrentVersion, true);
            settings.LastUpdateCheck = DateTimeOffset.UtcNow;
            await SaveSettingsAsync();
            if (manifest is null) MessageBox.Show(this, T("当前已是最新版本，或更新清单未通过安全校验。"), T("检查完成"), MessageBoxButton.OK, MessageBoxImage.Information);
            else ShowUpdate(manifest);
            StatusText.Text = T("更新检查完成");
        }
        catch (Exception ex) { StatusText.Text = T("更新检查失败"); MessageBox.Show(this, ex.Message, T("更新检查失败"), MessageBoxButton.OK, MessageBoxImage.Information); }
        finally
        {
            checkingUpdates = false;
            UpdateCheckButton.Content = T("检查更新");
            UpdateCheckButton.IsEnabled = true;
        }
    }

    private void ShowUpdate(UpdateManifest manifest)
    {
        var result = MessageBox.Show(this, $"{T("发现新版本")} {manifest.Version}{Environment.NewLine}{Environment.NewLine}{manifest.Changelog}{Environment.NewLine}{Environment.NewLine}{T("发布日期：")}{manifest.PublishedAt:yyyy-MM-dd}{Environment.NewLine}{Environment.NewLine}{T("“是”打开发布页；“否”忽略此版本；“取消”稍后再提醒。")}", T("CloudDrive Player 更新"), MessageBoxButton.YesNoCancel, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes) Process.Start(new ProcessStartInfo(manifest.ReleasePage) { UseShellExecute = true });
        else if (result == MessageBoxResult.No) { settings.IgnoredVersion = manifest.Version; _ = SaveSettingsAsync(); }
        else { settings.UpdateReminderAfter = DateTimeOffset.UtcNow.AddHours(24); _ = SaveSettingsAsync(); }
    }

    private async Task SaveSettingsAsync() { await new SettingsStore(statePath).SaveAsync(settings); }
    private void ApplyTheme() => ThemePalette.Apply(Application.Current.Resources,
        ThemePalette.NormalizeMode(settings.ThemeMode, settings.DarkTheme), coverAccent, settings.ThemeAccent);

    private void RefreshCoverTheme(string? key, int generation)
    {
        CoverImage.Source = null;
        currentArtwork = null;
        if (coverAccent is not null)
        {
            coverAccent = null;
            ApplyTheme();
        }
        if (key is not null) _ = LoadCoverThemeAsync(key, generation);
    }

    private async Task LoadCoverThemeAsync(string key, int generation)
    {
        await coverReadGate.WaitAsync();
        try
        {
            if (!playbackGeneration.IsCurrent(generation)) return;
            var directory = settings.CoverCacheDirectory;
            var byteLimit = settings.MaxCoverBytes;
            var (image, accent) = await Task.Run(() => CoverTheme.Read(directory, key, byteLimit));
            if (!playbackGeneration.IsCurrent(generation)) return;
            CoverImage.Source = image;
            currentArtwork = image is not null ? new Uri(Path.GetFullPath(Path.Combine(directory, key + ".img"))) : null;
            PublishMediaState();
            if (accent is not null)
            {
                coverAccent = accent;
                ApplyTheme();
            }
        }
        finally { coverReadGate.Release(); }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        themeMessageSource = PresentationSource.FromVisual(this) as HwndSource;
        themeMessageSource?.AddHook(ThemeWindowMessage);
        mediaControls = SystemMediaControlsFactory.Create(this);
        mediaControls.PlayRequested += PlayRequested;
        mediaControls.PauseRequested += PauseRequested;
        mediaControls.NextRequested += NextRequested;
        mediaControls.PreviousRequested += PreviousRequested;
        PublishMediaState();
    }

    private IntPtr ThemeWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int settingChanged = 0x001A, systemColorChanged = 0x0015, themeChanged = 0x031A;
        if ((message is settingChanged or systemColorChanged or themeChanged) && pendingThemeRefresh?.Status != DispatcherOperationStatus.Pending)
            pendingThemeRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyTheme));
        return IntPtr.Zero;
    }

    private void PublishMediaState()
    {
        lastMediaPublish = Environment.TickCount64;
        mediaControls.Publish(!shuttingDown && current is { } track && (openingTrack || player is not null)
            ? new SystemMediaState(track.Title, track.Artist, track.Album, currentArtwork, player?.IsPlaying == true, player?.Position ?? TimeSpan.Zero, CurrentDuration)
            : new SystemMediaState("", "", "", null, false, TimeSpan.Zero, null));
    }

    private bool canClose;
    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (applyingSettings) return;
        if (shuttingDown) return;
        shuttingDown = true;
        scanRequest?.Cancel();
        themeMessageSource?.RemoveHook(ThemeWindowMessage);
        pendingThemeRefresh?.Abort();
        mediaControls.PlayRequested -= PlayRequested;
        mediaControls.PauseRequested -= PauseRequested;
        mediaControls.NextRequested -= NextRequested;
        mediaControls.PreviousRequested -= PreviousRequested;
        PublishMediaState();
        var retire = ResetPlaybackAsync();
        try
        {
            await mediaControls.DisposeAsync();
            await retire;
            if (localOutput is not null) await localOutput.DisposeAsync();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            dav?.Dispose();
            canClose = true;
            // Defer closing to avoid calling Close inside its own Closing event.
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private void Toast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => { timer.Stop(); ToastBorder.Visibility = Visibility.Collapsed; };
        timer.Start();
    }

    public ObservableCollection<TrackRow> VisibleTracks => visibleTracks;

    public sealed class TrackRow
    {
        public Track Track { get; set; }
        public string Id => Track.Id;
        public string Title => Track.Title;
        public string Artist => Track.Artist;
        public string Album => Track.Album;
        public string Format => Track.Format;
        public string DurationText => Track.DurationMilliseconds is long duration ? FormatTime(TimeSpan.FromMilliseconds(duration)) : "—";
        public int DisplayIndex { get; set; }
        public TrackRow(Track track) => Track = track;
    }
}
