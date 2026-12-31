using CloudDrivePlayer.Core;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace CloudDrivePlayer.App;

public partial class SettingsWindow : Window
{
    public AppSettings Result { get; private set; }
    public string Password { get; private set; } = "";
    public bool TestConnection { get; private set; }
    private readonly Func<AppSettings, Task> checkUpdates;
    private readonly string settingsRoot;
    private readonly Action<string> migrationStatus;
    private readonly string savedPassword;
    private string language = "zh-CN";
    private bool changingLanguage;

    public SettingsWindow(AppSettings settings, bool focusConnection, Func<AppSettings, Task> checkUpdates, string settingsRoot, Action<string> migrationStatus, string savedPassword = "")
    {
        InitializeComponent();
        this.checkUpdates = checkUpdates;
        this.settingsRoot = Path.GetFullPath(settingsRoot);
        this.migrationStatus = migrationStatus;
        this.savedPassword = savedPassword;
        Result = settings;
        language = string.Equals(settings.Language, "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : "zh-CN";
        ServerBox.Text = settings.ServerUrl;
        RootBox.Text = settings.RootPath;
        UsernameBox.Text = settings.Username;
        ExcludedBox.Text = string.Join(", ", settings.ExcludedDirectories);
        TimeoutBox.Text = settings.TimeoutSeconds.ToString();
        RetryBox.Text = settings.RetryCount.ToString();
        ConcurrencyBox.Text = settings.ScanConcurrency.ToString();
        DatabaseBox.Text = settings.DatabasePath;
        CacheBox.Text = settings.CacheDirectory;
        LogsBox.Text = settings.LogDirectory;
        TempBox.Text = settings.TempDirectory;
        CoversBox.Text = settings.CoverCacheDirectory;
        LyricsBox.Text = settings.LyricsCacheDirectory;
        BuffersBox.Text = settings.DownloadBufferDirectory;
        ManifestCacheBox.Text = settings.ManifestCachePath;
        SecretPathBox.Text = settings.SecretFile;
        StorageRootBox.Text = settings.DataDirectory;
        LocalOutputCheck.IsChecked = settings.EnableLocalRangeOutput;
        LocalPortBox.Text = settings.LocalRangePort.ToString();
        UpdatesCheck.IsChecked = settings.CheckUpdates;
        ManifestBox.Text = settings.UpdateManifestUrl;
        FrequencyBox.Text = settings.UpdateFrequencyHours.ToString();
        IgnoredBox.Text = settings.IgnoredVersion;
        ThemeBox.SelectedValue = ThemePalette.NormalizeMode(settings.ThemeMode, settings.DarkTheme);
        AccentBox.SelectedValue = settings.ThemeAccent is "forest" or "clay" or "teal" or "amber" ? settings.ThemeAccent : "forest";
        changingLanguage = true;
        LanguageBox.SelectedValue = language;
        changingLanguage = false;
        ApplyLanguage();
        UpdateStoragePreview();
        Loaded += (_, _) => FitToWorkArea();
        if (focusConnection) Loaded += (_, _) => ServerBox.Focus();
    }

    private string T(string text) => Localization.Translate(text, language);

    private void ApplyLanguage() => Localization.Apply(this, language);

    private void FitToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        MaxWidth = workArea.Width;
        MaxHeight = workArea.Height;
        MinWidth = Math.Min(MinWidth, Math.Max(560, workArea.Width - 16));
        MinHeight = Math.Min(MinHeight, Math.Max(440, workArea.Height - 16));
        Width = Math.Min(Width, workArea.Width - 16);
        Height = Math.Min(Height, workArea.Height - 16);
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
    }

    public void ReportMigration(string message)
    {
        MigrationStatus.Text = message;
        migrationStatus(message);
    }

    private AppSettings Collect()
    {
        var server = ServerBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(server) && (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))) throw new InvalidOperationException("服务器地址必须以 https:// 或 http:// 开头。");
        if (!string.IsNullOrWhiteSpace(ManifestBox.Text) && (!Uri.TryCreate(ManifestBox.Text.Trim(), UriKind.Absolute, out var manifest) || manifest.Scheme != Uri.UriSchemeHttps)) throw new InvalidOperationException(T("更新清单必须使用 HTTPS。"));
        string Absolute(string path) => Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(settingsRoot, path));
        var data = Absolute(StorageRootBox.Text);
        var cache = Absolute(CacheBox.Text.Trim());
        var database = Absolute(DatabaseBox.Text.Trim());
        var logs = Absolute(LogsBox.Text.Trim());
        var temp = Absolute(TempBox.Text.Trim());
        var covers = Absolute(CoversBox.Text.Trim());
        var lyrics = Absolute(LyricsBox.Text.Trim());
        var buffers = Absolute(BuffersBox.Text.Trim());
        var manifestPath = Absolute(ManifestCacheBox.Text.Trim());
        var secretPath = Absolute(SecretPathBox.Text.Trim());
        var paths = new[] { cache, logs, temp, covers, lyrics, buffers };
        for (var i = 0; i < paths.Length; i++)
            for (var j = i + 1; j < paths.Length; j++)
                if (StorageMigrator.IsWithin(paths[i], paths[j]) || StorageMigrator.IsWithin(paths[j], paths[i])) throw new InvalidOperationException(T("缓存、日志、临时、封面、歌词和流缓冲目录不能互相嵌套。"));
        if (new[] { database, manifestPath, secretPath }.Any(file => paths.Any(directory => StorageMigrator.IsWithin(file, directory)))) throw new InvalidOperationException(T("数据库、清单与凭据文件不能放在可迁移目录内部。"));
        var outputEnabled = LocalOutputCheck.IsChecked == true;
        var port = Result.LocalRangePort;
        if (outputEnabled && (!int.TryParse(LocalPortBox.Text, out port) || port is < 0 or > 65535))
            throw new InvalidOperationException(T("本机流端口必须介于 0 和 65535 之间。"));
        return new AppSettings
        {
            EnableLocalRangeOutput = outputEnabled, LocalRangePort = port,
            ServerUrl = server.TrimEnd('/'), RootPath = string.IsNullOrWhiteSpace(RootBox.Text) ? "/" : RootBox.Text.Trim(), Username = UsernameBox.Text.Trim(),
            TimeoutSeconds = Parse(TimeoutBox.Text, 30, 5, 180), RetryCount = Parse(RetryBox.Text, 2, 0, 5), ScanConcurrency = Parse(ConcurrencyBox.Text, 3, 1, 8),
            ExcludedDirectories = ExcludedBox.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
            DataDirectory = data, DatabasePath = database, CacheDirectory = cache, LogDirectory = logs, TempDirectory = temp, CoverCacheDirectory = covers, LyricsCacheDirectory = lyrics, DownloadBufferDirectory = buffers, ManifestCachePath = manifestPath, SecretFile = secretPath,
            CheckUpdates = UpdatesCheck.IsChecked == true, UpdateManifestUrl = ManifestBox.Text.Trim(), UpdateFrequencyHours = Parse(FrequencyBox.Text, 24, 1, 720), IgnoredVersion = string.IsNullOrWhiteSpace(IgnoredBox.Text) ? null : IgnoredBox.Text.Trim(), ThemeMode = ThemeBox.SelectedValue as string ?? "system", DarkTheme = (ThemeBox.SelectedValue as string ?? "system") == "dark", ThemeAccent = AccentBox.SelectedValue as string ?? "forest",
            LastUpdateCheck = Result.LastUpdateCheck, UpdateReminderAfter = Result.UpdateReminderAfter, Language = language,
            MaxCoverBytes = Result.MaxCoverBytes
        };
    }

    private static int Parse(string value, int fallback, int minimum, int maximum) => int.TryParse(value, out var parsed) ? Math.Clamp(parsed, minimum, maximum) : fallback;

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingLanguage || LanguageBox.SelectedValue is not string selected || selected == language) return;
        language = selected;
        ApplyLanguage();
        UpdateStoragePreview();
    }

    private TextBox? PathBox(string tag) => tag switch
    {
        "Database" => DatabaseBox,
        "Cache" => CacheBox,
        "Logs" => LogsBox,
        "Temp" => TempBox,
        "Covers" => CoversBox,
        "Lyrics" => LyricsBox,
        "Buffers" => BuffersBox,
        "Manifest" => ManifestCacheBox,
        "Secret" => SecretPathBox,
        _ => null
    };

    private static string InitialDirectory(string path, string fallback)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
        return !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory) ? directory : fallback;
    }

    private void BrowseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || PathBox(tag) is not TextBox target) return;
        var dialog = new OpenFolderDialog { Title = T("选择目录"), InitialDirectory = InitialDirectory(target.Text, settingsRoot) };
        if (dialog.ShowDialog(this) == true) { target.Text = dialog.FolderName; UpdateStoragePreview(); }
    }

    private void BrowseStorageRootButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("选择存储根目录"), InitialDirectory = InitialDirectory(StorageRootBox.Text, settingsRoot) };
        if (dialog.ShowDialog(this) != true) return;
        var layout = StoragePathLayout.Apply(Result, dialog.FolderName);
        StorageRootBox.Text = layout.DataDirectory;
        DatabaseBox.Text = layout.DatabasePath;
        CacheBox.Text = layout.CacheDirectory;
        LogsBox.Text = layout.LogDirectory;
        TempBox.Text = layout.TempDirectory;
        CoversBox.Text = layout.CoverCacheDirectory;
        LyricsBox.Text = layout.LyricsCacheDirectory;
        BuffersBox.Text = layout.DownloadBufferDirectory;
        ManifestCacheBox.Text = layout.ManifestCachePath;
        SecretPathBox.Text = layout.SecretFile;
        UpdateStoragePreview();
    }

    private void UpdateStoragePreview()
    {
        StoragePreviewText.Text = string.Join(Environment.NewLine,
            $"{T("曲库数据库")}: {DatabaseBox.Text}",
            $"{T("缓存与素材")}: {CacheBox.Text}",
            $"{T("日志 / 临时 / 封面 / 歌词 / 流")}: {LogsBox.Text} · {TempBox.Text} · {CoversBox.Text} · {LyricsBox.Text} · {BuffersBox.Text}",
            $"{T("更新清单 / 凭据")}: {ManifestCacheBox.Text} · {SecretPathBox.Text}");
    }

    private void BrowseRootButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var candidate = CollectConnectionOnly();
            if (string.IsNullOrWhiteSpace(candidate.ServerUrl)) throw new InvalidOperationException(T("请先填写服务器地址。"));
            var password = string.IsNullOrEmpty(PasswordBox.Password) ? savedPassword : PasswordBox.Password;
            var picker = new WebDavFolderPickerWindow(candidate, password, language, RootBox.Text);
            picker.Owner = this;
            if (picker.ShowDialog() == true) RootBox.Text = picker.SelectedPath;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, T("无法浏览 WebDAV 目录"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private AppSettings CollectConnectionOnly()
    {
        var server = ServerBox.Text.Trim();
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) throw new InvalidOperationException("服务器地址必须以 https:// 或 http:// 开头。");
        return new AppSettings
        {
            ServerUrl = server.TrimEnd('/'), RootPath = "/", Username = UsernameBox.Text.Trim(),
            TimeoutSeconds = Parse(TimeoutBox.Text, 30, 5, 180), RetryCount = Parse(RetryBox.Text, 2, 0, 5), ScanConcurrency = Parse(ConcurrencyBox.Text, 3, 1, 8)
        };
    }

    private void BrowseFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || PathBox(tag) is not TextBox target) return;
        var current = Path.GetFullPath(target.Text);
        var dialog = new SaveFileDialog
        {
            Title = T("选择文件"),
            InitialDirectory = InitialDirectory(current, settingsRoot),
            FileName = Path.GetFileName(current),
            Filter = "All files (*.*)|*.*",
            OverwritePrompt = false,
            CheckPathExists = true,
            AddExtension = false
        };
        if (dialog.ShowDialog(this) == true) { target.Text = dialog.FileName; UpdateStoragePreview(); }
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = Collect();
            using var client = new WebDavClient(settings, PasswordBox.Password);
            TestConnection = await client.TestConnectionAsync();
            MessageBox.Show(this, TestConnection ? T("连接成功。") : T("服务器已响应，但根目录为空或无法列举。"), T("WebDAV 测试"), MessageBoxButton.OK, TestConnection ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, T("连接测试失败"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        try { await checkUpdates(Collect()); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, T("更新检查失败"), MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Result = Collect();
            Password = PasswordBox.Password;
            DialogResult = true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, T("设置有误"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
