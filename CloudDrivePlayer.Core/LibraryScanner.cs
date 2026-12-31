using System.Collections.Concurrent;
using System.Diagnostics;

namespace CloudDrivePlayer.Core;

public sealed class LibraryScanner
{
    private readonly WebDavClient client;
    private readonly int concurrency;
    private readonly HashSet<string> excluded;
    private readonly string? coverCacheDirectory;
    private readonly int maximumCoverBytes;
    public LibraryScanner(WebDavClient client, int concurrency = 3, IEnumerable<string>? excludedDirectories = null, string? coverCacheDirectory = null, int maximumCoverBytes = 4 * 1024 * 1024) { this.client = client; this.concurrency = Math.Clamp(concurrency, 1, 8); excluded = new HashSet<string>(excludedDirectories ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase); this.coverCacheDirectory = coverCacheDirectory; this.maximumCoverBytes = Math.Clamp(maximumCoverBytes, 0, 32 * 1024 * 1024); }

    public async Task<(IReadOnlyList<Track> Tracks, LibrarySnapshot Snapshot)> ScanAsync(IEnumerable<Track> cached, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();
        var previous = cached.ToDictionary(track => track.Url, StringComparer.OrdinalIgnoreCase);
        var next = new ConcurrentDictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        var found = new List<(DavResource Resource, Uri Uri, string Relative)>();
        var lyricResources = new Dictionary<string, DavResource>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(Uri Uri, string Relative)>();
        queue.Enqueue((client.Root, ""));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(current.Uri.AbsoluteUri)) continue;
            progress?.Report($"读取目录 {current.Relative}");
            foreach (var item in await client.PropFindAsync(current.Uri, cancellationToken))
            {
                Uri uri;
                try { uri = client.ResolveHref(item.Href); }
                catch (InvalidDataException) { continue; } // Ignore a malformed/out-of-root entry without aborting the in-scope scan.
                if (uri == current.Uri) continue;
                var fileName = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath.TrimEnd('/')));
                var relative = string.IsNullOrEmpty(current.Relative) ? fileName : current.Relative + "/" + fileName;
                // Validate decoded path segments too: encoded slash/backslash must not smuggle a
                // non-child through the raw URI-path check or create nested local relative paths.
                var rootPath = Uri.UnescapeDataString(client.Root.AbsolutePath);
                var parentPath = Uri.UnescapeDataString(current.Uri.AbsolutePath).TrimEnd('/') + "/";
                var childPath = Uri.UnescapeDataString(uri.AbsolutePath);
                var sameOrigin = uri.Scheme == client.Root.Scheme && string.Equals(uri.Host, client.Root.Host, StringComparison.OrdinalIgnoreCase) && uri.Port == client.Root.Port;
                var inConfiguredRoot = childPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase);
                var directSuffix = inConfiguredRoot && childPath.StartsWith(parentPath, StringComparison.OrdinalIgnoreCase) ? childPath[parentPath.Length..].TrimEnd('/') : "";
                var directChild = directSuffix.Length > 0 && directSuffix.IndexOfAny(new[] { '/', '\\' }) < 0 && directSuffix is not "." and not "..";
                if (!sameOrigin || !inConfiguredRoot || !directChild) continue;
                if (item.IsCollection)
                {
                    if (!excluded.Contains(relative)) queue.Enqueue((uri, relative));
                    continue;
                }
                if (AudioFormats.IsAudio(fileName) && !IsExcludedByAncestor(relative)) found.Add((item, uri, relative));
                else if (AudioFormats.IsLyrics(fileName)) lyricResources[uri.AbsoluteUri] = item;
            }
        }

        var semaphore = new SemaphoreSlim(concurrency);
        var changed = 0;
        await Task.WhenAll(found.Select(async entry =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var resource = entry.Resource;
                var unchanged = previous.TryGetValue(entry.Uri.AbsoluteUri, out var old) && old.Size == resource.Size && (resource.ETag is not null || resource.LastModified is not null) && string.Equals(old.ETag, resource.ETag, StringComparison.Ordinal) && old.LastModified == resource.LastModified;
                // Validators identify unchanged remote bytes. A missing optional local artwork cache is not a reason to download audio again; an explicit future refresh can rebuild artwork.
                if (unchanged)
                {
                    var decodedName = Uri.UnescapeDataString(Path.GetFileName(entry.Uri.AbsolutePath));
                    var decodedTitle = string.Equals(old!.Title, Path.GetFileNameWithoutExtension(old.FileName), StringComparison.Ordinal)
                        ? Path.GetFileNameWithoutExtension(decodedName)
                        : old.Title;
                    next[entry.Uri.AbsoluteUri] = old with { FileName = decodedName, RelativePath = entry.Relative, Title = decodedTitle };
                    return;
                }
                var fileName = Uri.UnescapeDataString(Path.GetFileName(entry.Uri.AbsolutePath));
                var title = Path.GetFileNameWithoutExtension(fileName);
                var artist = "未知艺术家";
                var album = "未知专辑";
                long? duration = null;
                int? bitrate = null;
                int? sampleRate = null;
                string? trackCoverKey = null;
                byte[]? head = null;
                try { head = await client.ReadAudioHeaderAsync(entry.Uri, cancellationToken); }
                catch (OperationCanceledException) { throw; }
                catch { /* optional metadata read failure must not drop indexed audio */ }
                if (head is not null)
                {
                    try
                    {
                        var tail = Path.GetExtension(fileName).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? await client.ReadAudioTailAsync(entry.Uri, resource.Size, cancellationToken) : null;
                        var metadata = MetadataReader.Read(head, fileName, resource.Size, tail, maximumCoverBytes);
                        title = metadata.Title; artist = metadata.Artist; album = metadata.Album; duration = metadata.DurationMilliseconds; bitrate = metadata.Bitrate; sampleRate = metadata.SampleRate;
                        if (metadata.Artwork is not null && coverCacheDirectory is not null) trackCoverKey = ArtworkCache.Put(coverCacheDirectory, metadata.Artwork, maximumCoverBytes);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { /* corrupt optional tags must not drop a valid audio resource */ }
                }
                var lyricsUri = new Uri(entry.Uri, Path.GetFileNameWithoutExtension(fileName) + ".lrc");
                var track = new Track(entry.Uri.AbsoluteUri, entry.Uri.AbsoluteUri, entry.Relative, fileName, title, artist, album, Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant(), resource.Size, resource.LastModified, resource.ETag, duration, bitrate, sampleRate, lyricsUri.AbsoluteUri, CoverCacheKey: trackCoverKey);
                if (old?.IsFavorite == true || old?.LastPlayed is not null) track = track with { IsFavorite = old.IsFavorite, LastPlayed = old.LastPlayed };
                next[entry.Uri.AbsoluteUri] = track;
                Interlocked.Increment(ref changed);
            }
            finally { semaphore.Release(); }
        }));
        timer.Stop();
        foreach (var key in next.Keys.ToArray())
        {
            var track = next[key];
            var lyricsUri = new Uri(track.Url);
            var lrc = new Uri(lyricsUri, Path.GetFileNameWithoutExtension(track.FileName) + ".lrc");
            next[key] = lyricResources.TryGetValue(lrc.AbsoluteUri, out var lyric)
                ? track with { LyricsUrl = lrc.AbsoluteUri, LyricsETag = lyric.ETag, LyricsLastModified = lyric.LastModified }
                : track with { LyricsUrl = null, LyricsETag = null, LyricsLastModified = null };
        }
        var removed = previous.Keys.Count(key => !next.ContainsKey(key));
        return (next.Values.OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(), new LibrarySnapshot(next.Count, changed, removed, timer.Elapsed));
    }

    private bool IsExcludedByAncestor(string relative)
    {
        var normalized = relative.Trim('/');
        while (normalized.Length > 0)
        {
            if (excluded.Contains(normalized)) return true;
            var slash = normalized.LastIndexOf('/');
            if (slash < 0) break;
            normalized = normalized[..slash];
        }
        return false;
    }
}
