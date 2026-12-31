using System.Text.Json.Serialization;

namespace CloudDrivePlayer.Core;

public sealed record Track(
    string Id,
    string Url,
    string RelativePath,
    string FileName,
    string Title,
    string Artist,
    string Album,
    string Format,
    long Size,
    DateTimeOffset? LastModified,
    string? ETag,
    long? DurationMilliseconds,
    int? Bitrate,
    int? SampleRate,
    string? LyricsUrl = null,
    bool IsFavorite = false,
    DateTimeOffset? LastPlayed = null,
    string? LyricsETag = null,
    DateTimeOffset? LyricsLastModified = null,
    string? CoverCacheKey = null);

public sealed record DavResource(string Href, bool IsCollection, long Size, DateTimeOffset? LastModified, string? ETag, string? ContentType);
public sealed record LrcLine(long TimeMilliseconds, string Text);
public sealed record UpdateManifest(string Version, string ReleasePage, string DownloadPage, string Changelog, DateTimeOffset? PublishedAt, string MinimumSupportedVersion, string? Sha256);
public sealed record LibrarySnapshot(int Total, int NewOrChanged, int Removed, TimeSpan Elapsed);

public sealed class AppSettings
{
    public string ServerUrl { get; set; } = "";
    public string RootPath { get; set; } = "/";
    public List<string> ExcludedDirectories { get; set; } = new();
    public string Username { get; set; } = "";
    public string SecretFile { get; set; } = "credentials.dpapi";
    public int TimeoutSeconds { get; set; } = 30;
    public int RetryCount { get; set; } = 2;
    public int ScanConcurrency { get; set; } = 3;
    public string DataDirectory { get; set; } = "Data";
    public string DatabasePath { get; set; } = "Data/library.sqlite3";
    public string CacheDirectory { get; set; } = "Data/cache";
    public string LogDirectory { get; set; } = "Data/logs";
    public string TempDirectory { get; set; } = "Data/temp";
    public string CoverCacheDirectory { get; set; } = "Data/covers";
    public string LyricsCacheDirectory { get; set; } = "Data/lyrics";
    public string DownloadBufferDirectory { get; set; } = "Data/streams";
    public string ManifestCachePath { get; set; } = "Data/update-manifest.json";
    public string UpdateManifestUrl { get; set; } = "";
    public int UpdateFrequencyHours { get; set; } = 24;
    public bool CheckUpdates { get; set; } = true;
    public bool EnableLocalRangeOutput { get; set; } = false;
    public int LocalRangePort { get; set; } = 0;
    public int MaxCoverBytes { get; set; } = 4 * 1024 * 1024;
    public string? IgnoredVersion { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public DateTimeOffset? UpdateReminderAfter { get; set; }
    public bool DarkTheme { get; set; } = true;
    public string ThemeMode { get; set; } = "dark";
    public string ThemeAccent { get; set; } = "forest";
    public string Language { get; set; } = "zh-CN";
}
