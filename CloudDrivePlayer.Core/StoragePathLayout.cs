namespace CloudDrivePlayer.Core;

public static class StoragePathLayout
{
    public static AppSettings Apply(AppSettings settings, string rootDirectory)
    {
        var root = Path.GetFullPath(rootDirectory);
        return new AppSettings
        {
            ServerUrl = settings.ServerUrl,
            RootPath = settings.RootPath,
            ExcludedDirectories = settings.ExcludedDirectories,
            Username = settings.Username,
            SecretFile = Path.Combine(root, "credentials.dpapi"),
            TimeoutSeconds = settings.TimeoutSeconds,
            RetryCount = settings.RetryCount,
            ScanConcurrency = settings.ScanConcurrency,
            DataDirectory = root,
            DatabasePath = Path.Combine(root, "library.sqlite3"),
            CacheDirectory = Path.Combine(root, "cache"),
            LogDirectory = Path.Combine(root, "logs"),
            TempDirectory = Path.Combine(root, "temp"),
            CoverCacheDirectory = Path.Combine(root, "covers"),
            LyricsCacheDirectory = Path.Combine(root, "lyrics"),
            DownloadBufferDirectory = Path.Combine(root, "streams"),
            ManifestCachePath = Path.Combine(root, "update-manifest.json"),
            UpdateManifestUrl = settings.UpdateManifestUrl,
            UpdateFrequencyHours = settings.UpdateFrequencyHours,
            CheckUpdates = settings.CheckUpdates,
            IgnoredVersion = settings.IgnoredVersion,
            LastUpdateCheck = settings.LastUpdateCheck,
            UpdateReminderAfter = settings.UpdateReminderAfter,
            DarkTheme = settings.DarkTheme,
            Language = settings.Language
        };
    }
}
