using CloudDrivePlayer.Core;
using System.IO;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CloudDrivePlayer.App;

public partial class MainWindow : Window
{
    private const string CurrentVersion = "0.1.0";
    private readonly string statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudDrivePlayer", "settings.json");
    private readonly ObservableCollection<TrackRow> allTracks = new();
    private readonly ObservableCollection<TrackRow> visibleTracks = new();
    private readonly DispatcherTimer playbackTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private AppSettings settings = new();
    private LibraryStore? store;
    private WebDavClient? dav;
    private StreamProxy? proxy;
    private readonly DpapiSecretStore secrets = new();
    private readonly LyricsCache lyricsCache = new();
    private MediaPlayer? player;
    private TrackRow? current;
    private List<LrcLine> lyrics = new();
    private string viewMode = "all";
    private bool repeat;
    private bool shuffled;
    private bool draggingPosition;
    private int lastLyricIndex = -1;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        TrackGrid.ItemsSource = visibleTracks;
        playbackTimer.Tick += PlaybackTimer_Tick;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        settings = await new SettingsStore(statePath).LoadAsync();
        NormalizeStoragePaths();
        ApplyTheme();
        EnsureDirectories();
        store = new LibraryStore(settings.DatabasePath);
        foreach (var track in await store.LoadAsync()) allTracks.Add(new TrackRow(track));
        RefreshList();
        RefreshLibraryStats();
        if (!string.IsNullOrWhiteSpace(settings.ServerUrl))
        {
            ConnectionText.Text = $"{settings.ServerUrl}\n{settings.RootPath}";
            _ = SynchronizeAsync(false);
        }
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
        var dialog = new SettingsWindow(settings, focusConnection, CheckUpdatesForSettingsAsync, Path.GetDirectoryName(statePath)!, value => StatusText.Text = value) { Owner = this };
        if (dialog.ShowDialog() != true) return;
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
            ConnectButton.Content = string.IsNullOrWhiteSpace(settings.ServerUrl) ? "连接" : "已配置";
            ConnectionText.Text = string.IsNullOrWhiteSpace(settings.ServerUrl) ? "Not connected" : $"{settings.ServerUrl}\n{settings.RootPath}";
            ApplyTheme();
            if (proxy is not null) { await proxy.DisposeAsync(); proxy = null; }
            if (dav is not null) { dav.Dispose(); dav = null; }
            if (dialog.TestConnection) await TestConnectionAsync();
            Toast("设置已保存；路径已校验迁移，旧数据仍保留。 ");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"保存或迁移未完成，原设置保持不变。\n\n{ex.Message}", "设置未更改", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e) => await SynchronizeAsync(true);

    private async Task SynchronizeAsync(bool showFailure)
    {
        if (!await EnsureClientAsync()) return;
        ScanButton.IsEnabled = false;
        StatusText.Text = "正在同步…";
        try
        {
            var previous = allTracks.Select(row => row.Track).ToArray();
            var scanner = new LibraryScanner(dav!, settings.ScanConcurrency, settings.ExcludedDirectories);
            var progress = new Progress<string>(message => StatusText.Text = message);
            var result = await scanner.ScanAsync(previous, progress);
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
            StatusText.Text = $"已同步 {result.Snapshot.Total} 首 · 更新 {result.Snapshot.NewOrChanged} · {result.Snapshot.Elapsed.TotalSeconds:0.0}s";
            HeroSubtitle.Text = result.Snapshot.Total == 0 ? "指定目录中没有受支持的音频文件。" : $"{result.Snapshot.Total:N0} 首曲目已就绪，只读取音频头部与匹配歌词。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "同步失败";
            if (showFailure) MessageBox.Show(this, ex.Message, "WebDAV 同步失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            else HeroSubtitle.Text = "曲库同步暂不可用，可稍后手动重试。";
        }
        finally { ScanButton.IsEnabled = true; }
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
            proxy = new StreamProxy(dav);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "连接配置无效", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }

    private async Task TestConnectionAsync()
    {
        try
        {
            if (!await EnsureClientAsync()) return;
            StatusText.Text = await dav!.TestConnectionAsync() ? "WebDAV 连接成功" : "连接已建立，目录为空";
            Toast(StatusText.Text);
        }
        catch (Exception ex) { StatusText.Text = "连接失败"; MessageBox.Show(this, ex.Message, "连接测试失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static string GetSecretPath(AppSettings value) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(value.SecretFile))!, Path.GetFileName(value.SecretFile));

    private void TrackGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TrackGrid.SelectedItem is TrackRow row) _ = PlayAsync(row);
    }

    private async Task PlayAsync(TrackRow row)
    {
        if (!await EnsureClientAsync()) return;
        try
        {
            player?.Stop();
            player?.Close();
            player = new MediaPlayer();
            player.Volume = VolumeSlider.Value;
            player.MediaOpened += Player_MediaOpened;
            player.MediaEnded += Player_MediaEnded;
            player.MediaFailed += Player_MediaFailed;
            current = row;
            current.Track = current.Track with { LastPlayed = DateTimeOffset.UtcNow };
            await PersistLibraryAsync();
            lastLyricIndex = -1;
            PositionSlider.Value = 0;
            DurationText.Text = row.Track.DurationMilliseconds is long duration ? FormatTime(TimeSpan.FromMilliseconds(duration)) : "--:--";
            NowTitle.Text = row.Track.Title; NowArtist.Text = row.Track.Artist; NowAlbum.Text = row.Track.Album;
            BarTitle.Text = row.Track.Title; BarArtist.Text = row.Track.Artist;
            StreamStatus.Text = "OPENING RANGE STREAM";
            TrackGrid.SelectedItem = row;
            var remote = new Uri(row.Track.Url);
            player.Open(proxy!.StreamUri(row.Track.Id, remote, row.Track.Size));
            player.Play();
            PlayPauseButton.Content = "Ⅱ";
            playbackTimer.Start();
            await LoadLyricsAsync(row);
        }
        catch (Exception ex) { StreamStatus.Text = "STREAM ERROR"; MessageBox.Show(this, ex.Message, "无法播放曲目", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async Task LoadLyricsAsync(TrackRow row)
    {
        lyrics.Clear();
        LyricsList.ItemsSource = null;
        LyricsEmpty.Visibility = Visibility.Visible;
        if (string.IsNullOrWhiteSpace(row.Track.LyricsUrl) || dav is null) return;
        try
        {
            var text = await lyricsCache.GetOrFetchAsync(row.Track.LyricsUrl, row.Track.LyricsETag, row.Track.LyricsLastModified, settings.LyricsCacheDirectory, () => dav.ReadLyricsAsync(new Uri(row.Track.LyricsUrl)));
            if (text is null) return;
            lyrics = LrcParser.Parse(text).ToList();
            LyricsList.ItemsSource = lyrics;
            LyricsEmpty.Visibility = lyrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { LyricsEmpty.Text = "歌词暂不可用"; }
    }

    private void Player_MediaOpened(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            var duration = player?.NaturalDuration.HasTimeSpan == true ? player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            if (duration > TimeSpan.Zero) { PositionSlider.Maximum = duration.TotalSeconds; DurationText.Text = FormatTime(duration); }
            StreamStatus.Text = "STREAMING FROM WEBDAV";
        });
    }

    private void Player_MediaEnded(object? sender, EventArgs e) => Dispatcher.Invoke(() => { if (repeat && current is not null) _ = PlayAsync(current); else NextTrack(); });
    private void Player_MediaFailed(object? sender, ExceptionEventArgs e) => Dispatcher.Invoke(() => { StreamStatus.Text = "UNSUPPORTED BY WINDOWS MEDIA FOUNDATION"; Toast("此格式或服务器 Range 响应无法由当前 Windows 解码器播放。 "); });

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        if (player?.NaturalDuration.HasTimeSpan != true) return;
        var position = player.Position;
        if (!draggingPosition) PositionSlider.Value = Math.Clamp(position.TotalSeconds, 0, PositionSlider.Maximum);
        PositionText.Text = FormatTime(position);
        if (lyrics.Count == 0) return;
        var active = -1;
        for (var i = 0; i < lyrics.Count && lyrics[i].TimeMilliseconds <= position.TotalMilliseconds; i++) active = i;
        if (active != lastLyricIndex)
        {
            lastLyricIndex = active;
            if (active >= 0) { LyricsList.SelectedIndex = active; LyricsList.ScrollIntoView(lyrics[active]); }
        }
    }

    private static string FormatTime(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) { if (player is null) { if (visibleTracks.Count > 0) _ = PlayAsync(visibleTracks[0]); return; } if (player.CanPause) { player.Pause(); PlayPauseButton.Content = "▶"; } else { player.Play(); PlayPauseButton.Content = "Ⅱ"; } }
    private void PreviousButton_Click(object sender, RoutedEventArgs e) => PreviousTrack();
    private void NextButton_Click(object sender, RoutedEventArgs e) => NextTrack();
    private void PreviousTrack() { if (current is null || visibleTracks.Count == 0) return; var i = visibleTracks.IndexOf(current); _ = PlayAsync(visibleTracks[Math.Max(0, i - 1)]); }
    private void NextTrack() { if (visibleTracks.Count == 0) return; var i = current is null ? -1 : visibleTracks.IndexOf(current); if (shuffled) i = Random.Shared.Next(visibleTracks.Count); else i = (i + 1) % visibleTracks.Count; _ = PlayAsync(visibleTracks[i]); }
    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!IsLoaded || player?.NaturalDuration.HasTimeSpan != true) return; if (draggingPosition) PositionText.Text = FormatTime(TimeSpan.FromSeconds(PositionSlider.Value)); }
    private void PositionSlider_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => draggingPosition = true;
    private void PositionSlider_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) { if (player is not null) player.Position = TimeSpan.FromSeconds(PositionSlider.Value); draggingPosition = false; }
    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (player is not null) player.Volume = VolumeSlider.Value; }
    private void RepeatButton_Click(object sender, RoutedEventArgs e) { repeat = !repeat; RepeatButton.Foreground = repeat ? new SolidColorBrush(Color.FromRgb(169, 231, 203)) : new SolidColorBrush(Color.FromRgb(135, 147, 158)); Toast(repeat ? "已开启单曲循环" : "已关闭循环"); }
    private void ShuffleButton_Click(object sender, RoutedEventArgs e) { shuffled = !shuffled; Toast(shuffled ? "已开启随机播放" : "已关闭随机播放"); }
    private void TrackGrid_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && TrackGrid.SelectedItem is TrackRow row) _ = PlayAsync(row); }
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Space && !(Keyboard.FocusedElement is TextBox)) { PlayPauseButton_Click(this, new RoutedEventArgs()); e.Handled = true; } else if (e.Key == Key.MediaPlayPause) PlayPauseButton_Click(this, new RoutedEventArgs()); else if (e.Key == Key.MediaNextTrack) NextTrack(); else if (e.Key == Key.MediaPreviousTrack) PreviousTrack(); }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string id) return;
        var row = allTracks.FirstOrDefault(track => track.Track.Id == id);
        if (row is null) return;
        row.Track = row.Track with { IsFavorite = !row.Track.IsFavorite };
        RefreshList(); await PersistLibraryAsync();
    }
    private async void BarFavoriteButton_Click(object sender, RoutedEventArgs e) { if (current is null) return; current.Track = current.Track with { IsFavorite = !current.Track.IsFavorite }; await PersistLibraryAsync(); Toast(current.Track.IsFavorite ? "已加入收藏" : "已取消收藏"); }
    private void TrackGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private void RefreshList()
    {
        IEnumerable<TrackRow> rows = allTracks;
        if (viewMode == "favorites") rows = rows.Where(row => row.Track.IsFavorite);
        else if (viewMode == "recent") rows = rows.Where(row => row.Track.LastPlayed is not null).OrderByDescending(row => row.Track.LastPlayed);
        else if (viewMode == "albums") rows = rows.OrderBy(row => row.Track.Album).ThenBy(row => row.Track.Title);
        else if (viewMode == "folders") rows = rows.OrderBy(row => row.Track.RelativePath);
        var query = SearchBox?.Text?.Trim();
        if (!string.IsNullOrEmpty(query)) rows = rows.Where(row => (row.Track.Title + " " + row.Track.Artist + " " + row.Track.Album + " " + row.Track.RelativePath).Contains(query, StringComparison.CurrentCultureIgnoreCase));
        visibleTracks.Clear();
        var displayIndex = 1;
        foreach (var row in rows) { row.DisplayIndex = displayIndex++; visibleTracks.Add(row); }
        TrackGrid.Items.Refresh();
        EmptyState.Visibility = visibleTracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TrackGrid.Visibility = visibleTracks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (viewMode == "all") { ListTitle.Text = "所有曲目"; PageTitle.Text = "云端音乐库"; }
        else if (viewMode == "favorites") { ListTitle.Text = "你的收藏"; PageTitle.Text = "Favorites"; }
        else if (viewMode == "recent") { ListTitle.Text = "最近播放"; PageTitle.Text = "Recently played"; }
        else if (viewMode == "albums") { ListTitle.Text = "按专辑排序"; PageTitle.Text = "Albums"; }
        else { ListTitle.Text = "按文件夹浏览"; PageTitle.Text = "Folders"; }
    }

    private void RefreshLibraryStats() { LibraryCountText.Text = $"{allTracks.Count:N0} tracks"; }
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
        lyrics = LrcParser.Parse(LrcParser.Decode(File.ReadAllBytes(picker.FileName))).ToList();
        LyricsList.ItemsSource = lyrics;
        LyricsEmpty.Visibility = lyrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Toast($"已载入 {lyrics.Count} 行歌词");
    }

    private async void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        var choice = MessageBox.Show(this, "要打开当前歌曲所在的 WebDAV 路径吗？\n\n云端路径：" + (current?.Track.RelativePath ?? "未播放"), "曲目信息", MessageBoxButton.OKCancel, MessageBoxImage.Information);
        await Task.CompletedTask;
    }

    private async Task DelayedUpdateCheckAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (!settings.CheckUpdates || string.IsNullOrWhiteSpace(settings.UpdateManifestUrl)) return;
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
        if (string.IsNullOrWhiteSpace(candidate.UpdateManifestUrl)) throw new InvalidOperationException("请先配置 HTTPS 更新清单地址。");
        var manifest = await new UpdateService().CheckAsync(candidate, CurrentVersion, true);
        if (manifest is null) MessageBox.Show(this, "当前已是最新版本，或更新清单未通过安全校验。", "检查完成", MessageBoxButton.OK, MessageBoxImage.Information);
        else ShowUpdate(manifest);
    }

    private async Task CheckUpdatesManuallyAsync()
    {
        try
        {
            StatusText.Text = "正在检查更新…";
            if (string.IsNullOrWhiteSpace(settings.UpdateManifestUrl)) throw new InvalidOperationException("请先在设置中配置 HTTPS 更新清单地址。");
            var manifest = await new UpdateService().CheckAsync(settings, CurrentVersion, true);
            settings.LastUpdateCheck = DateTimeOffset.UtcNow;
            await SaveSettingsAsync();
            if (manifest is null) MessageBox.Show(this, "当前已是最新版本，或更新清单未通过安全校验。", "检查完成", MessageBoxButton.OK, MessageBoxImage.Information);
            else ShowUpdate(manifest);
            StatusText.Text = "更新检查完成";
        }
        catch (Exception ex) { StatusText.Text = "更新检查失败"; MessageBox.Show(this, ex.Message, "更新检查失败", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void ShowUpdate(UpdateManifest manifest)
    {
        var result = MessageBox.Show(this, $"发现新版本 {manifest.Version}\n\n{manifest.Changelog}\n\n发布日期：{manifest.PublishedAt:yyyy-MM-dd}\n\n“是”打开发布页；“否”忽略此版本；“取消”稍后再提醒。", "CloudDrive Player 更新", MessageBoxButton.YesNoCancel, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes) Process.Start(new ProcessStartInfo(manifest.ReleasePage) { UseShellExecute = true });
        else if (result == MessageBoxResult.No) { settings.IgnoredVersion = manifest.Version; _ = SaveSettingsAsync(); }
        else { settings.UpdateReminderAfter = DateTimeOffset.UtcNow.AddHours(24); _ = SaveSettingsAsync(); }
    }

    private async Task SaveSettingsAsync() { await new SettingsStore(statePath).SaveAsync(settings); }
    private void ApplyTheme()
    {
        var dark = settings.DarkTheme;
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#0B0E13" : "#F3F5F7"));
        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#F0F2F5" : "#20262D"));
    }

    private async void MainWindow_Closed(object? sender, EventArgs e)
    {
        playbackTimer.Stop();
        player?.Stop(); player?.Close();
        if (proxy is not null) await proxy.DisposeAsync();
        dav?.Dispose();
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
