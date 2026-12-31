using CloudDrivePlayer.Core;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

var tests = new (string Name, Func<Task> Run)[]
{
    ("LRC timestamps, duplicate timestamps and sorting", TestLrc),
    ("LRC UTF-8 and GBK decoding", TestLrcEncoding),
    ("MP3 and FLAC technical metadata parsing", TestAudioMetadata),
    ("SemVer pre-release and ignored update policy", TestVersions),
    ("Playback queue navigation and repeat", TestPlaybackQueue),
    ("Playback generation gate rejects stale events", TestPlaybackGeneration),
    ("System media controls mock publishes and clears state", TestSystemMediaControlsMock),
    ("Local range output stays unbound until requested", TestLazyProxy),
    ("Library cache atomic round trip", TestLibraryStore),
    ("Storage root maps all paths and preserves settings", TestStoragePathLayout),
    ("Storage migration copies and validates", TestMigration),
    ("Storage migration failure keeps source intact", TestMigrationRollback),
    ("Storage batch rolls back when settings commit fails", TestMigrationBatchRollback),
    ("Progress failure after commit preserves destinations", TestMigrationProgressAfterCommit),
    ("Basic authentication requires HTTPS off loopback", TestBasicAuthRequiresHttps),
    ("Malformed ranges and case-mismatched roots are rejected", TestWebDavRangeAndRootValidation),
    ("Streaming proxy caps chunked upstream bodies", TestStreamProxyExactCopy),
    ("Streaming proxy validates byte Content-Range", TestStreamProxyRangeValidation),
    ("Playback Range proxy retries and serves bounded grants", PlaybackIntegrationTests.RangeProxyAsync),
    ("Scanner metadata bounded regressions and large cache", ScannerMetadataRegressionTests.RunAsync),
    ("Scanner uses PROPFIND and bounded Range only", TestScanTraffic),
    ("Metadata cache hit avoids repeated audio reads", TestScanCache),
    ("Update check failure is silent and bounded", TestUpdateFailure),
    ("Official GitHub release is checked when the URL is empty", TestOfficialUpdateSource),
    ("Official release requires a matching stable installer and SHA-256", TestOfficialUpdateValidation),
    ("Valid update manifests prompt and are cached", TestUpdatePrompt),
    ("Invalid update manifests fail silently on automatic checks", TestMalformedUpdateSilent),
    ("Update manifest needs HTTPS and SHA-256", TestUpdateManifestPolicy),
    ("Portable SMTC contract publishes routes, clears and disposes", SystemMediaControlsRegressionTests.RunAsync)
};
var failures = new List<string>();
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures.Add($"FAIL {name}: {ex}"); Console.Error.WriteLine(failures[^1]); }
}
Console.WriteLine($"\n{tests.Length - failures.Count}/{tests.Length} checks passed");
return failures.Count == 0 ? 0 : 1;

static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static string TemporaryDirectory() { var path = Path.Combine(AppContext.BaseDirectory, "test-temp", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
static void DeleteTestDirectory(string path) { if (Directory.Exists(path)) Directory.Delete(path, true); }

static Task TestLrc()
{
    var parsed = LrcParser.Parse("[00:02.50]later\n[00:01.2][00:03.45]line\n[ar:person]");
    Assert(parsed.Count == 3, "expected three timestamped lines");
    Assert(parsed[0].TimeMilliseconds == 1200 && parsed[1].TimeMilliseconds == 2500 && parsed[2].TimeMilliseconds == 3450, "timestamps should normalize and sort");
    Assert(parsed[0].Text == "line" && parsed[2].Text == "line", "multiple timestamps share the line text");
    return Task.CompletedTask;
}

static Task TestLrcEncoding()
{
    var utf8 = Encoding.UTF8.GetBytes("[00:01.00]你好");
    Assert(LrcParser.Decode(utf8).Contains("你好"), "UTF-8 should decode");
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    var gbk = Encoding.GetEncoding(936).GetBytes("[00:01.00]歌曲");
    Assert(LrcParser.Decode(gbk).Contains("歌曲"), "GBK should decode when UTF-8 has replacement characters");
    return Task.CompletedTask;
}

static Task TestPlaybackQueue()
{
    var queue = new PlaybackQueue(new Random(17));
    queue.SetTracks(new[] { "a", "b", "c" });
    Assert(queue.CurrentId == "a", "first track should be selected");
    Assert(queue.MoveNext(false, false) == "b", "next should advance");
    Assert(queue.MovePrevious() == "a", "previous should rewind");
    Assert(queue.MoveNext(true, false) == "a", "repeat should keep current track");
    queue.Select("c");
    Assert(queue.CurrentId == "c", "selection should set the current track");
    return Task.CompletedTask;
}

static Task TestPlaybackGeneration()
{
    var gate = new PlaybackGenerationGate();
    var first = gate.Begin();
    var second = gate.Begin();
    Assert(!gate.IsCurrent(first) && gate.IsCurrent(second), "new track should invalidate pending previous-track work");
    gate.Invalidate();
    Assert(!gate.IsCurrent(second), "closing playback should invalidate pending asynchronous work");
    return Task.CompletedTask;
}

static Task TestSystemMediaControlsMock()
{
    var controls = new NullSystemMediaControls();
    var state = new SystemMediaState("Title", "Artist", "Album", null, true, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));
    controls.Publish(state);
    Assert(controls.LastPublished == state, "mockable SMTC boundary should publish current metadata/state");
    controls.DisposeAsync().AsTask().GetAwaiter().GetResult();
    Assert(controls.LastPublished is null, "SMTC state should clear on disposal");
    return Task.CompletedTask;
}

static Task TestLazyProxy()
{
    using var client = new WebDavClient(new AppSettings { ServerUrl = "http://127.0.0.1:1", RootPath = "/" });
    var proxy = new StreamProxy(client);
    Assert(proxy.BaseUri.Port == 0, "constructing optional local output must not bind a listener or consume a port");
    proxy.DisposeAsync().AsTask().GetAwaiter().GetResult();
    return Task.CompletedTask;
}

static Task TestAudioMetadata()
{
    var mp3 = new byte[] { 0xFF, 0xFB, 0x90, 0x64 };
    var parsedMp3 = MetadataReader.Read(mp3, "fallback.mp3", 320_000);
    Assert(parsedMp3.Bitrate == 128_000 && parsedMp3.SampleRate == 44100 && parsedMp3.DurationMilliseconds == 20_000, "MP3 header should expose bitrate, sample rate and estimated duration");
    var id3v1 = new byte[128]; Encoding.ASCII.GetBytes("TAG").CopyTo(id3v1, 0); Encoding.Latin1.GetBytes("Tail title").CopyTo(id3v1, 3); Encoding.Latin1.GetBytes("Tail artist").CopyTo(id3v1, 33); Encoding.Latin1.GetBytes("Tail album").CopyTo(id3v1, 63);
    var parsedId3v1 = MetadataReader.Read(Array.Empty<byte>(), "fallback.mp3", 128, id3v1);
    Assert(parsedId3v1.Title == "Tail title" && parsedId3v1.Artist == "Tail artist" && parsedId3v1.Album == "Tail album", "ID3v1 footer metadata should be decoded when supplied as a tail range");
    var flac = new byte[42]; Encoding.ASCII.GetBytes("fLaC").CopyTo(flac, 0); flac[4] = 0x80; flac[5] = 0; flac[6] = 0; flac[7] = 34;
    var sampleRate = 44100UL; var totalSamples = 44100UL * 20; var packed = sampleRate << 44 | totalSamples; System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(flac.AsSpan(18, 8), packed);
    var parsedFlac = MetadataReader.Read(flac, "sample.flac", 5000);
    Assert(parsedFlac.SampleRate == 44100 && parsedFlac.DurationMilliseconds == 20_000, "FLAC STREAMINFO should expose sample rate and duration");
    return Task.CompletedTask;
}

static Task TestVersions()
{
    Assert(VersionPolicy.IsNewer("v1.2.0", "1.1.9"), "new patch/minor should be newer");
    Assert(!VersionPolicy.IsNewer("1.0.0-rc.2", "1.0.0"), "pre-release is older than stable");
    Assert(!VersionPolicy.IsValid("1.0.0-01"), "numeric prerelease identifiers cannot have leading zeroes");
    Assert(!VersionPolicy.IsValid("01.0.0"), "core version identifiers cannot have leading zeroes");
    Assert(VersionPolicy.IsNewer("1.0.0", "1.0.0-rc.4"), "stable is newer than pre-release");
    var settings = new AppSettings();
    var manifest = new UpdateManifest("1.1.0", "https://example.org/release", "https://example.org/download", "Fixes", DateTimeOffset.UtcNow, "1.0.0", new string('a', 64));
    Assert(VersionPolicy.ShouldPrompt(settings, manifest, "1.0.0"), "safe newer update should prompt");
    settings.IgnoredVersion = "1.1.0";
    Assert(!VersionPolicy.ShouldPrompt(settings, manifest, "1.0.0"), "ignored version should not prompt");
    return Task.CompletedTask;
}

static async Task TestLibraryStore()
{
    var dir = TemporaryDirectory();
    try
    {
        var database = Path.Combine(dir, "library.sqlite3");
        var store = new LibraryStore(database);
        var track = new Track("id", "https://example.org/a.mp3", "a.mp3", "a.mp3", "Title", "Artist", "Album", "MP3", 123, DateTimeOffset.UtcNow, "tag", 1000, 128000, 44100);
        await store.SaveAsync(new[] { track });
        var loaded = await store.LoadAsync();
        Assert(loaded.Count == 1 && loaded[0].Title == "Title", "saved SQLite track should load");
        Assert(File.Exists(database), "catalog should be an SQLite database file");
        await store.CheckpointAsync();
        Assert(File.Exists(database), "WAL checkpoint should preserve the main catalog");
        await store.CheckpointAsync();
        Assert((await store.LoadAsync()).Count == 1, "repeated checkpoint and reload should preserve rows");
        await store.SaveAsync(Array.Empty<Track>());
        Assert((await store.LoadAsync()).Count == 0, "empty library transaction should replace prior rows");
    }
    finally { DeleteTestDirectory(dir); }
}

static Task TestStoragePathLayout()
{
    var root = Path.Combine(Path.GetTempPath(), "CloudDrivePlayer.StorageRoot");
    var settings = new AppSettings { ServerUrl = "https://example.org/dav", RootPath = "/Music/", Username = "listener", TimeoutSeconds = 44, RetryCount = 4, ScanConcurrency = 6, UpdateManifestUrl = "https://example.org/manifest.json", UpdateFrequencyHours = 36, Language = "en-US", DarkTheme = false };
    var layout = StoragePathLayout.Apply(settings, root);
    Assert(layout.DataDirectory == Path.GetFullPath(root), "data root should normalize to an absolute path");
    Assert(layout.DatabasePath == Path.Combine(root, "library.sqlite3") && layout.CacheDirectory == Path.Combine(root, "cache"), "database and cache should use the default layout");
    Assert(layout.LogDirectory == Path.Combine(root, "logs") && layout.TempDirectory == Path.Combine(root, "temp"), "logs and temporary files should use the default layout");
    Assert(layout.CoverCacheDirectory == Path.Combine(root, "covers") && layout.LyricsCacheDirectory == Path.Combine(root, "lyrics") && layout.DownloadBufferDirectory == Path.Combine(root, "streams"), "media directories should use the default layout");
    Assert(layout.ManifestCachePath == Path.Combine(root, "update-manifest.json") && layout.SecretFile == Path.Combine(root, "credentials.dpapi"), "manifest and credentials should use the default layout");
    Assert(layout.ServerUrl == settings.ServerUrl && layout.RootPath == settings.RootPath && layout.Username == settings.Username && layout.TimeoutSeconds == settings.TimeoutSeconds && layout.RetryCount == settings.RetryCount && layout.ScanConcurrency == settings.ScanConcurrency, "connection settings should remain unchanged");
    Assert(layout.UpdateManifestUrl == settings.UpdateManifestUrl && layout.UpdateFrequencyHours == settings.UpdateFrequencyHours && layout.Language == settings.Language && !layout.DarkTheme, "appearance and update settings should remain unchanged");
    return Task.CompletedTask;
}

static async Task TestMigration()
{
    var dir = TemporaryDirectory();
    try
    {
        var source = Path.Combine(dir, "from"); var destination = Path.Combine(dir, "to");
        Directory.CreateDirectory(Path.Combine(source, "nested")); await File.WriteAllTextAsync(Path.Combine(source, "nested", "a.txt"), "payload");
        var progress = new List<double>();
        await StorageMigrator.MigrateDirectoryAsync(source, destination, new InlineProgress(progress.Add));
        Assert(await File.ReadAllTextAsync(Path.Combine(destination, "nested", "a.txt")) == "payload", "copied bytes must match");
        Assert(progress.Last() == 1, "migration should report completion");
        Assert(File.Exists(Path.Combine(source, "nested", "a.txt")), "source should remain until app restarts and new location is validated");
    }
    finally { DeleteTestDirectory(dir); }
}

static async Task TestMigrationRollback()
{
    var dir = TemporaryDirectory();
    try
    {
        var source = Path.Combine(dir, "from"); var destination = Path.Combine(dir, "occupied");
        Directory.CreateDirectory(source); Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(source, "good.txt"), "payload"); await File.WriteAllTextAsync(Path.Combine(destination, "keep.txt"), "keep");
        try { await StorageMigrator.MigrateDirectoryAsync(source, destination); throw new InvalidOperationException("non-empty destination should fail"); }
        catch (IOException) { }
        Assert(File.Exists(Path.Combine(source, "good.txt")), "source remains after failure");
        Assert(await File.ReadAllTextAsync(Path.Combine(destination, "keep.txt")) == "keep", "destination remains untouched");
        Assert(!Directory.EnumerateDirectories(dir).Any(path => Path.GetFileName(path).Contains("migrating-")), "failed stage is rolled back");
    }
    finally { DeleteTestDirectory(dir); }
}

static async Task TestMigrationBatchRollback()
{
    var dir = TemporaryDirectory();
    try
    {
        var source = Path.Combine(dir, "source"); var target = Path.Combine(dir, "target");
        Directory.CreateDirectory(source); await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "safe");
        try
        {
            await StorageMigrationBatch.MigrateAsync(new[] { (Source: source, Destination: target, IsDirectory: true) }, commit: _ => throw new IOException("settings write failed"));
            throw new InvalidOperationException("failing settings commit should abort migration");
        }
        catch (IOException) { }
        Assert(Directory.Exists(source) && File.Exists(Path.Combine(source, "data.txt")), "old storage must remain intact");
        Assert(!Directory.Exists(target), "new destination is removed on commit failure");
    }
    finally { DeleteTestDirectory(dir); }
}

static async Task TestMigrationProgressAfterCommit()
{
    var dir = TemporaryDirectory();
    try
    {
        var source = Path.Combine(dir, "source"); var target = Path.Combine(dir, "target");
        Directory.CreateDirectory(source); await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "safe");
        var committed = false;
        try
        {
            await StorageMigrationBatch.MigrateAsync(new[] { (Source: source, Destination: target, IsDirectory: true) }, new InlineProgress(value => { if (committed && value == 1) throw new IOException("progress callback failed"); }), commit: _ => { committed = true; return Task.CompletedTask; });
            throw new InvalidOperationException("throwing completion progress should propagate");
        }
        catch (IOException ex) when (ex.Message == "progress callback failed") { }
        Assert(committed && File.Exists(Path.Combine(target, "data.txt")), "a callback failure after commit must not roll back committed destinations");
    }
    finally { DeleteTestDirectory(dir); }
}

static Task TestBasicAuthRequiresHttps()
{
    try
    {
        using var _ = new WebDavClient(new AppSettings { ServerUrl = "http://music.example/dav/", RootPath = "/" }, password: "secret");
        throw new InvalidOperationException("password-only Basic auth over remote HTTP must be refused");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("HTTPS")) { }
    return Task.CompletedTask;
}

static async Task TestWebDavRangeAndRootValidation()
{
    var settings = new AppSettings { ServerUrl = "http://127.0.0.1:1", RootPath = "/Music/" };
    using var client = new WebDavClient(settings);
    foreach (var malformed in new[] { "bytes=invalid", "items=0-1", "bytes=0-1,2-3" })
    {
        try { using var _ = await client.OpenStreamAsync(new Uri("http://127.0.0.1:1/Music/song.mp3"), malformed, CancellationToken.None); throw new InvalidOperationException("malformed range should fail before network access"); }
        catch (ArgumentException) { }
    }
    try { client.ResolveHref("/music/song.mp3"); throw new InvalidOperationException("case-mismatched path should not be within root"); }
    catch (InvalidDataException) { }
}

static async Task TestStreamProxyExactCopy()
{
    var oversized = new NonSeekableReadStream(Enumerable.Repeat((byte)7, 117).ToArray());
    using var output = new MemoryStream();
    await StreamProxy.CopyExactlyAsync(oversized, output, 100, CancellationToken.None);
    Assert(output.Length == 100 && output.ToArray().All(value => value == 7), "proxy must emit exactly the requested bytes from a chunked body");

    var shortBody = new NonSeekableReadStream(Enumerable.Repeat((byte)7, 17).ToArray());
    using var shortOutput = new MemoryStream();
    try { await StreamProxy.CopyExactlyAsync(shortBody, shortOutput, 100, CancellationToken.None); throw new InvalidOperationException("short upstream body must abort range streaming"); }
    catch (EndOfStreamException) { }
}

static Task TestStreamProxyRangeValidation()
{
    using var valid = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(new byte[16]) };
    valid.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 15, 100);
    Assert(StreamProxy.HasExpectedRange(valid, 0, 15, 100), "valid byte Content-Range should be accepted");
    using var wrongUnit = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(new byte[16]) };
    wrongUnit.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 15, 100) { Unit = "items" };
    Assert(!StreamProxy.HasExpectedRange(wrongUnit, 0, 15, 100), "non-byte Content-Range should be rejected");
    return Task.CompletedTask;
}

static async Task TestScanTraffic()
{
    await using var fake = new FakeDavServer();
    using var client = new WebDavClient(SettingsFor(fake.Url));
    var result = await new LibraryScanner(client).ScanAsync(Array.Empty<Track>());
    Assert(result.Tracks.Count == 1, "only supported audio should be indexed");
    Assert(fake.GetAudioCount == 2 && fake.SeenRanges.OrderBy(x => x).SequenceEqual(new string?[] { "bytes=0-262143", "bytes=995904-999999" }.OrderBy(x => x)), "metadata reads must use bounded header and 4KiB ID3v1 footer ranges");
    Assert(fake.FullAudioGets == 0, "no whole-audio GET should be issued");
    Assert(fake.LyricsGets == 0, "lyric bytes should only be fetched on playback, not during scanning");
    Assert(fake.SeenMethods.Count(method => method == "PROPFIND") == 1, "scan should list via PROPFIND");
    Assert(result.Tracks[0].LyricsUrl is not null, "same-name LRC should be linked");
    Assert(result.Tracks[0].FileName == "天空.mp3" && result.Tracks[0].Title == "Tail title" && result.Tracks[0].RelativePath == "天空.mp3", "percent-encoded UTF-8 WebDAV filenames and ID3v1 metadata should be decoded for display");
}

static async Task TestScanCache()
{
    await using var fake = new FakeDavServer();
    using var client = new WebDavClient(SettingsFor(fake.Url));
    var first = await new LibraryScanner(client).ScanAsync(Array.Empty<Track>());
    var reads = fake.GetAudioCount;
    var second = await new LibraryScanner(client).ScanAsync(first.Tracks);
    Assert(second.Tracks.Count == 1 && fake.GetAudioCount == reads, "matching size/ETag/Last-Modified avoids repeated metadata reads");
    Assert(second.Tracks[0].Title == "Tail title" && second.Tracks[0].FileName == "天空.mp3", "unchanged cached tracks should preserve tag metadata and migrate encoded filenames");
}

static async Task TestUpdateFailure()
{
    var settings = new AppSettings { UpdateManifestUrl = "https://127.0.0.1:1/manifest.json" };
    var result = await new UpdateService().CheckAsync(settings, "1.0.0", false);
    Assert(result is null, "automatic network failure should produce no prompt");
}

static async Task TestOfficialUpdateSource()
{
    var handler = new FixedResponseHandler(HttpStatusCode.OK, OfficialReleaseJson());
    var manifest = await new UpdateService(handler).CheckAsync(new AppSettings { ManifestCachePath = "" }, "1.0.0", true);
    Assert(handler.RequestUri?.AbsoluteUri == "https://api.github.com/repos/ml-308/CloudDrivePlayer/releases/latest", "empty manifest URL should use the official GitHub latest-release endpoint");
    Assert(handler.UserAgent?.Contains("CloudDrivePlayer/0.1.6", StringComparison.Ordinal) == true, "GitHub API request should have an identifying User-Agent");
    Assert(handler.Accept?.Contains("application/vnd.github+json", StringComparison.Ordinal) == true, "GitHub API request should accept its JSON media type");
    Assert(manifest?.Version == "1.2.0" && manifest.Sha256 == new string('b', 64), "official release should become a validated update prompt");
}

static async Task TestOfficialUpdateValidation()
{
    var invalidResponses = new[]
    {
        OfficialReleaseJson(includeDigest: false),
        OfficialReleaseJson(digest: "sha256:not-a-64-character-hash"),
        OfficialReleaseJson(downloadUrl: "http://github.com/ml-308/CloudDrivePlayer/releases/download/v1.2.0/CloudDrivePlayer-Setup-1.2.0-win-x64.exe"),
        OfficialReleaseJson(downloadUrl: "https://github.com.attacker.example/ml-308/CloudDrivePlayer/releases/download/v1.2.0/CloudDrivePlayer-Setup-1.2.0-win-x64.exe"),
        OfficialReleaseJson(downloadUrl: "https://github.com/ml-308/CloudDrivePlayer/releases/download/v1.2.0/CloudDrivePlayer-Setup-1.2.0-win-arm64.exe"),
        OfficialReleaseJson(assetName: "CloudDrivePlayer-Setup-1.2.0-win-arm64.exe"),
        OfficialReleaseJson(releaseUrl: "http://github.com/ml-308/CloudDrivePlayer/releases/tag/v1.2.0"),
        OfficialReleaseJson(prerelease: true),
        OfficialReleaseJson(tag: "v1.2.0-rc.1")
    };
    foreach (var json in invalidResponses)
    {
        try
        {
            await new UpdateService(new FixedResponseHandler(HttpStatusCode.OK, json)).CheckAsync(new AppSettings(), "1.0.0", true);
            throw new InvalidOperationException("invalid official release metadata should fail validation");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("更新检查失败", StringComparison.Ordinal)) { }
    }
}

static string OfficialReleaseJson(string tag = "v1.2.0", string? downloadUrl = null, string? digest = null, string assetName = "CloudDrivePlayer-Setup-1.2.0-win-x64.exe", bool prerelease = false, bool includeDigest = true, string? releaseUrl = null)
{
    var resolvedDownloadUrl = downloadUrl ?? $"https://github.com/ml-308/CloudDrivePlayer/releases/download/{tag}/{assetName}";
    var resolvedDigest = digest ?? $"sha256:{new string('b', 64)}";
    var assets = includeDigest
        ? JsonSerializer.SerializeToElement(new[] { new { name = assetName, browser_download_url = resolvedDownloadUrl, digest = resolvedDigest } })
        : JsonSerializer.SerializeToElement(new[] { new { name = assetName, browser_download_url = resolvedDownloadUrl } });
    return JsonSerializer.Serialize(new
    {
        tag_name = tag,
        html_url = releaseUrl ?? $"https://github.com/ml-308/CloudDrivePlayer/releases/tag/{tag}",
        published_at = "2026-12-26T00:00:00Z",
        body = "Official release",
        draft = false,
        prerelease,
        assets
    });
}

static async Task TestUpdatePrompt()
{
    var dir = TemporaryDirectory();
    try
    {
        var manifestFixture = new UpdateManifest("1.2.0", "https://example.org/release", "https://example.org/app.zip", "Improvements", DateTimeOffset.Parse("2026-12-26T00:00:00Z"), "1.0.0", new string('a', 64));
        var json = JsonSerializer.Serialize(manifestFixture, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var handler = new FixedResponseHandler(HttpStatusCode.OK, json);
        var cache = Path.Combine(dir, "manifest.json");
        var settings = new AppSettings { UpdateManifestUrl = "https://updates.example.org/manifest.json", ManifestCachePath = cache };
        var manifest = await new UpdateService(handler).CheckAsync(settings, "1.0.0", true);
        Assert(handler.RequestUri?.AbsoluteUri == settings.UpdateManifestUrl, "configured custom manifest URL should remain the update source");
        Assert(manifest?.Version == "1.2.0", "new valid manifest should surface a prompt payload");
        Assert(File.Exists(cache) && (await File.ReadAllTextAsync(cache)).Contains("1.2.0"), "manifest cache should be written atomically");
    }
    finally { DeleteTestDirectory(dir); }
}

static async Task TestMalformedUpdateSilent()
{
    var handler = new FixedResponseHandler(HttpStatusCode.OK, "not-json");
    var settings = new AppSettings { UpdateManifestUrl = "https://updates.example.org/manifest.json" };
    var result = await new UpdateService(handler).CheckAsync(settings, "1.0.0", false);
    Assert(result is null, "malformed automatic update response should be silent");
    try { await new UpdateService(handler).CheckAsync(settings, "1.0.0", true); throw new InvalidOperationException("manual malformed response should report failure"); }
    catch (InvalidOperationException ex) when (ex.Message.Contains("更新检查失败")) { }
}

static Task TestUpdateManifestPolicy()
{
    var settings = new AppSettings();
    var invalid = new UpdateManifest("2.0.0", "http://example.org", "https://example.org/file", "", null, "1.0.0", new string('a', 64));
    Assert(!VersionPolicy.ShouldPrompt(settings, invalid, "1.0.0"), "release and download pages must be HTTPS");
    var invalidHash = invalid with { ReleasePage = "https://example.org/release", Sha256 = "not-a-hash" };
    Assert(!VersionPolicy.ShouldPrompt(settings, invalidHash, "1.0.0"), "manifest needs a SHA-256 value");
    Assert(!VersionPolicy.ShouldPrompt(settings, invalid with { ReleasePage = "https://user@example.org/release", DownloadPage = "https://example.org/file", Changelog = "change", PublishedAt = DateTimeOffset.UtcNow }, "1.0.0"), "HTTPS URLs with userinfo must be rejected");
    Assert(!VersionPolicy.ShouldPrompt(settings, invalid with { ReleasePage = "https://example.org/release", Changelog = "change", PublishedAt = DateTimeOffset.UtcNow.AddDays(1) }, "1.0.0"), "future release dates must be rejected");
    Assert(!VersionPolicy.ShouldPrompt(settings, invalid with { ReleasePage = "https://example.org/release", Changelog = " ", PublishedAt = DateTimeOffset.UtcNow }, "1.0.0"), "empty changelogs must be rejected");
    return Task.CompletedTask;
}

static AppSettings SettingsFor(Uri root) => new() { ServerUrl = $"{root.Scheme}://{root.Authority}", RootPath = root.AbsolutePath };
sealed class InlineProgress(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }

sealed class FixedResponseHandler(HttpStatusCode status, string content) : HttpMessageHandler
{
    public Uri? RequestUri { get; private set; }
    public string? UserAgent { get; private set; }
    public string? Accept { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestUri = request.RequestUri;
        UserAgent = request.Headers.UserAgent.ToString();
        Accept = request.Headers.Accept.ToString();
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") });
    }
}

sealed class NonSeekableReadStream(byte[] bytes) : Stream
{
    private int position;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => position; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) { var actual = Math.Min(count, bytes.Length - position); Array.Copy(bytes, position, buffer, offset, actual); position += actual; return actual; }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) { var actual = Math.Min(buffer.Length, bytes.Length - position); bytes.AsMemory(position, actual).CopyTo(buffer); position += actual; return ValueTask.FromResult(actual); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

sealed class FakeDavServer : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    public Uri Url { get; }
    public List<string> SeenMethods { get; } = new();
    public int GetAudioCount;
    public int FullAudioGets;
    public int LyricsGets;
    public string? LastRange;
    public List<string?> SeenRanges { get; } = new();

    public FakeDavServer()
    {
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Url = new Uri($"http://127.0.0.1:{port}/music/");
        loop = RunAsync();
    }

    private async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop.Token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, true);
                var requestLine = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(requestLine)) return;
                var parts = requestLine.Split(' ', 3);
                var method = parts[0];
                var path = parts.Length > 1 ? parts[1] : "/";
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                {
                    var colon = line.IndexOf(':');
                    if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
                lock (SeenMethods) SeenMethods.Add(method);
                if (method == "PROPFIND")
                {
                    const string xml = "<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\"><d:response><d:href>/music/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response><d:response><d:href>/music/%E5%A4%A9%E7%A9%BA.mp3</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontentlength>1000000</d:getcontentlength><d:getlastmodified>Tue, 01 Jan 2024 00:00:00 GMT</d:getlastmodified><d:getetag>\"one\"</d:getetag><d:getcontenttype>audio/mpeg</d:getcontenttype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response><d:response><d:href>/music/%E5%A4%A9%E7%A9%BA.lrc</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontentlength>16</d:getcontentlength><d:getetag>\"lyrics\"</d:getetag></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response><d:response><d:href>/music/readme.pdf</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontentlength>1024</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response></d:multistatus>";
                    await RespondAsync(stream, 207, "Multi-Status", "application/xml", Encoding.UTF8.GetBytes(xml));
                    return;
                }
                if (path.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase))
                {
                    LyricsGets++;
                    await RespondAsync(stream, 200, "OK", "text/plain", Encoding.UTF8.GetBytes("[00:01.00]line"));
                    return;
                }
                if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
                {
                    GetAudioCount++;
                    LastRange = headers.GetValueOrDefault("Range");
                    lock (SeenRanges) SeenRanges.Add(LastRange);
                    if (string.IsNullOrWhiteSpace(LastRange))
                    {
                        FullAudioGets++;
                        await RespondAsync(stream, 200, "OK", "audio/mpeg", new byte[1_000_000]);
                        return;
                    }
                    if (headers.TryGetValue("Range", out var requested) && requested.StartsWith("bytes=995904-999999", StringComparison.Ordinal))
                    {
                        var tail = new byte[4096]; var tagBytes = new byte[128]; Encoding.ASCII.GetBytes("TAG").CopyTo(tagBytes, 0); Encoding.ASCII.GetBytes("Tail title").CopyTo(tagBytes, 3); Encoding.ASCII.GetBytes("Tail artist").CopyTo(tagBytes, 33); Encoding.ASCII.GetBytes("Tail album").CopyTo(tagBytes, 63); Array.Copy(tagBytes, 0, tail, 4096 - 128, 128);
                        await RespondAsync(stream, 206, "Partial Content", "audio/mpeg", tail, "Content-Range: bytes 995904-999999/1000000\r\nAccept-Ranges: bytes\r\n"); return;
                    }
                    var bytes = new byte[262144]; bytes[0] = 0xFF; bytes[1] = 0xFB; bytes[2] = 0x90; bytes[3] = 0x64;
                    await RespondAsync(stream, 206, "Partial Content", "audio/mpeg", bytes, "Content-Range: bytes 0-262143/1000000\r\nAccept-Ranges: bytes\r\n");
                    return;
                }
                await RespondAsync(stream, 404, "Not Found", "text/plain", Array.Empty<byte>());
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string reason, string type, byte[] body, string extraHeaders = "")
    {
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n{extraHeaders}\r\n");
        await stream.WriteAsync(header);
        if (body.Length > 0) await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop();
        try { await loop; } catch { }
        stop.Dispose();
    }
}
