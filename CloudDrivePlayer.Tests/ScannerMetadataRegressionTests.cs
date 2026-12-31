using CloudDrivePlayer.Core;
using System.Net;
using System.Text;
using System.Xml.Linq;

internal static class ScannerMetadataRegressionTests
{
    public static async Task RunAsync()
    {
        await LargeCacheAndScopeAsync();
        MetadataFixtures();
    }

    private static async Task LargeCacheAndScopeAsync()
    {
        var handler = new LargeDavHandler();
        using var client = new WebDavClient(new AppSettings { ServerUrl = "http://127.0.0.1", RootPath = "/music/", RetryCount = 0 }, handler: handler);
        var scanner = new LibraryScanner(client, concurrency: 8, excludedDirectories: new[] { "skip" });
        var first = await scanner.ScanAsync(Array.Empty<Track>());
        if (first.Tracks.Count != 1000) throw new InvalidOperationException($"expected 1000 tracks, got {first.Tracks.Count}");
        if (handler.AudioGets != 1500 || handler.CompleteAudioBodyReads != 0 || handler.IgnoredRangeBodyReadCount != 0) throw new InvalidOperationException($"first scan must use bounded ranges; gets={handler.AudioGets}, full={handler.CompleteAudioBodyReads}, ignored-body={handler.IgnoredRangeBodyReadCount}");
        var gets = handler.AudioGets;
        var second = await scanner.ScanAsync(first.Tracks);
        if (second.Tracks.Count != 1000 || handler.AudioGets != gets) throw new InvalidOperationException("validator hit must avoid all audio GETs on second scan");
        if (second.Tracks.Any(t => t.FileName is "outside.mp3" or "escape.mp3")) throw new InvalidOperationException("out-of-scope or non-direct audio resource was indexed");
        if (second.Tracks.Any(t => t.RelativePath.StartsWith("skip/", StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("excluded directory leaked into scan");
        if (handler.IgnoredRangeBodyReadCount != 0) throw new InvalidOperationException("body of range-ignoring 200 response was read");
        if (handler.FullBodyReadCount != 0) throw new InvalidOperationException("audio response body was read without a Range request");
        if (handler.BodyBytesRead > 1000L * (262144 + 4096)) throw new InvalidOperationException($"audio body reads exceeded header/tail range cap: {handler.BodyBytesRead}");
        // A missing optional cover cache is not a remote-content change and must not trigger metadata GETs.
        var noCoverHandler = new LargeDavHandler();
        using var noCoverClient = new WebDavClient(new AppSettings { ServerUrl = "http://127.0.0.1", RootPath = "/music/", RetryCount = 0 }, handler: noCoverHandler);
        var cacheKeyTrack = first.Tracks[0] with { CoverCacheKey = new string('a', 64) };
        await new LibraryScanner(noCoverClient, coverCacheDirectory: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).ScanAsync(new[] { cacheKeyTrack }.Concat(first.Tracks.Skip(1)));
        if (noCoverHandler.AudioGets != 1) throw new InvalidOperationException($"missing cover cache should not invalidate validator hit; audio GETs={noCoverHandler.AudioGets}");
    }

    private static void MetadataFixtures()
    {
        var flacComments = BuildFlacComments("TITLE=Fixture title", "ARTIST=Fixture artist", "ALBUM=Fixture album");
        var flac = MetadataReader.Read(flacComments, "fallback.flac");
        if (flac.Title != "Fixture title" || flac.Artist != "Fixture artist" || flac.Album != "Fixture album") throw new InvalidOperationException("FLAC Vorbis comments did not parse");
        var picture = new byte[] { 1, 2, 3, 4 };
        var flacPicBytes = BuildFlacPicture(picture);
        var flacPic = MetadataReader.Read(flacPicBytes, "picture.flac", maximumArtworkBytes: 4);
        if (flacPic.Artwork is null || !flacPic.Artwork.SequenceEqual(picture)) throw new InvalidOperationException($"valid FLAC PICTURE did not parse, got={flacPic.Artwork?.Length ?? -1}");
        if (MetadataReader.Read(BuildFlacPicture(new byte[5]), "oversize.flac", maximumArtworkBytes: 4).Artwork is not null) throw new InvalidOperationException("oversized FLAC PICTURE must be rejected");
        if (MetadataReader.Read(BuildFlacPicture(picture, truncate: true), "truncated.flac").Artwork is not null) throw new InvalidOperationException("truncated FLAC PICTURE must be rejected");

        var mp4pic = new byte[] { 9, 8, 7, 6 };
        var valid = BuildMp4Covr(mp4pic);
        var m4a = MetadataReader.Read(valid, "fixture.m4a", maximumArtworkBytes: 4);
        if (m4a.Artwork is null || !m4a.Artwork.SequenceEqual(mp4pic)) throw new InvalidOperationException("contextual M4A covr did not parse");
        var mdatPayload = BuildAtom("mdat", BuildCovr(mp4pic));
        var lookalike = BuildAtom("moov", mdatPayload);
        if (MetadataReader.Read(lookalike, "lookalike.m4a").Artwork is not null) throw new InvalidOperationException("covr bytes inside mdat must not be accepted");
        var tooLarge = MetadataReader.Read(BuildMp4Covr(new byte[5]), "oversize.m4a", maximumArtworkBytes: 4);
        if (tooLarge.Artwork is not null) throw new InvalidOperationException("oversized M4A covr must be rejected");
        if (MetadataReader.Read(valid.AsSpan(0, valid.Length - 2).ToArray(), "truncated.m4a").Artwork is not null) throw new InvalidOperationException("truncated M4A atoms must be rejected");
        var giant = new byte[MetadataReader.MaximumPrefixBytes + 123];
        Array.Copy(valid, 0, giant, 0, Math.Min(valid.Length, giant.Length));
        if (MetadataReader.Read(giant, "bounded.m4a").Artwork is null) throw new InvalidOperationException("metadata in bounded prefix should remain readable");
        // Data after MaximumPrefixBytes is intentionally invisible; callers cannot discover moov metadata outside this bounded range.
        var late = new byte[MetadataReader.MaximumPrefixBytes + valid.Length]; Array.Copy(valid, 0, late, MetadataReader.MaximumPrefixBytes, valid.Length);
        if (MetadataReader.Read(late, "late.m4a").Artwork is not null) throw new InvalidOperationException("metadata beyond bounded prefix must not be scanned");
    }

    private static byte[] BuildFlacComments(params string[] items)
    {
        using var payload = new MemoryStream(); WriteLe(payload, 1); payload.WriteByte((byte)'v'); WriteLe(payload, items.Length);
        foreach (var item in items) { var bytes = Encoding.UTF8.GetBytes(item); WriteLe(payload, bytes.Length); payload.Write(bytes); }
        return BuildFlacBlock(4, payload.ToArray());
    }
    private static byte[] BuildFlacPicture(byte[] image, bool truncate = false)
    {
        using var p = new MemoryStream(); WriteBe(p, 3); var mime = Encoding.ASCII.GetBytes("image/png"); WriteBe(p, mime.Length); p.Write(mime); WriteBe(p, 0);
        for (var i = 0; i < 4; i++) WriteBe(p, 1); WriteBe(p, image.Length); p.Write(image);
        var bytes = BuildFlacBlock(6, p.ToArray()); return truncate ? bytes[..^2] : bytes;
    }
    private static byte[] BuildFlacBlock(int type, byte[] payload)
    {
        using var s = new MemoryStream(); s.Write("fLaC"u8); s.WriteByte((byte)(0x80 | type)); s.WriteByte((byte)(payload.Length >> 16)); s.WriteByte((byte)(payload.Length >> 8)); s.WriteByte((byte)payload.Length); s.Write(payload); return s.ToArray();
    }
    private static byte[] BuildMp4Covr(byte[] image) => BuildAtom("moov", BuildAtom("udta", BuildAtom("meta", new byte[] { 0, 0, 0, 0 }.Concat(BuildAtom("ilst", BuildCovr(image))).ToArray())));
    private static byte[] BuildCovr(byte[] image) => BuildAtom("covr", BuildAtom("data", new byte[] { 0, 0, 0, 13, 0, 0, 0, 0 }.Concat(image).ToArray()));
    private static byte[] BuildAtom(string type, byte[] payload)
    {
        var result = new byte[payload.Length + 8]; Write32(result, 0, result.Length); Encoding.ASCII.GetBytes(type).CopyTo(result, 4); payload.CopyTo(result, 8); return result;
    }
    private static void WriteLe(Stream s, int n) { Span<byte> b = stackalloc byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b, n); s.Write(b); }
    private static void WriteBe(Stream s, int n) { Span<byte> b = stackalloc byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b, n); s.Write(b); }
    private static void Write32(byte[] b, int offset, int n) => System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(offset, 4), n);

    private sealed class LargeDavHandler : HttpMessageHandler
    {
        public int AudioGets; public int CompleteAudioBodyReads; public int IgnoredRangeBodyReadCount; public int FullBodyReadCount; public long BodyBytesRead; public bool OutOfScopeAudioListed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method.Method == "PROPFIND")
            {
                var path = request.RequestUri!.AbsolutePath;
                var basePath = "/music/";
                var entries = new List<(string Href, bool Dir, int Index)> { (path, true, -1) };
                if (path == basePath)
                {
                    for (var i = 0; i < 1000; i++) entries.Add(($"/music/track{i:D4}.mp3", false, i));
                    entries.Add(("/music/skip/", true, -2));
                    // PROPFIND must be scoped to direct files. Reject lookalike and encoded-slash entries.
                    entries.Add(("/music/nested/escape.mp3", false, -5));
                    entries.Add(("/music/%2E%2E/escape.mp3", false, -6));
                    OutOfScopeAudioListed = true;
                }
                else if (path == "/music/skip/") entries.Add(("/music/skip/hidden.mp3", false, -4));
                else if (path == "/music/outside/") entries.Add(("/music/outside/evil.mp3", false, -5));
                var x = new XDocument(new XElement(XName.Get("multistatus", "DAV:"), entries.Select(e => new XElement(XName.Get("response", "DAV:"),
                    new XElement(XName.Get("href", "DAV:"), e.Href),
                    new XElement(XName.Get("propstat", "DAV:"),
                        new XElement(XName.Get("prop", "DAV:"),
                            new XElement(XName.Get("resourcetype", "DAV:"), e.Dir ? new XElement(XName.Get("collection", "DAV:")) : null),
                            new XElement(XName.Get("getcontentlength", "DAV:"), e.Dir ? "0" : "1000000"),
                            e.Index >= 0 && e.Index % 2 == 0 ? new XElement(XName.Get("getetag", "DAV:"), "\"e" + e.Index + "\"") : null,
                            e.Index >= 0 && e.Index % 2 == 1 ? new XElement(XName.Get("getlastmodified", "DAV:"), "Wed, 21 Oct 2015 07:28:00 GMT") : null),
                        new XElement(XName.Get("status", "DAV:"), "HTTP/1.1 200 OK"))))));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MultiStatus) { Content = new StringContent(x.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/xml") });
            }
            if (request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref AudioGets);
                var path = request.RequestUri!.AbsolutePath;
                var hasRange = request.Headers.Range is not null;
                if (hasRange && path.Contains("track", StringComparison.Ordinal))
                {
                    var i = int.Parse(Path.GetFileNameWithoutExtension(path).AsSpan(5));
                    if (i % 2 == 1) // server ignores Range; caller must reject without reading content
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new CountingContent(new byte[1_000_000], _ =>
                            {
                                Interlocked.Increment(ref IgnoredRangeBodyReadCount);
                                Interlocked.Increment(ref BodyBytesRead);
                            })
                        });
                    }
                    var ranged = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new CountingContent(new byte[262144], count => Interlocked.Add(ref BodyBytesRead, count))
                    };
                    ranged.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 262143, 1_000_000);
                    ranged.Content.Headers.ContentLength = 262144;
                    return Task.FromResult(ranged);
                }
                // A full-body GET on an audio URL is a failure even if its content is never requested.
                if (Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref FullBodyReadCount);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new CountingContent(new byte[1_000_000], count => Interlocked.Add(ref BodyBytesRead, count))
                    });
                }
                CompleteAudioBodyReads++;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
    private sealed class CountingContent : HttpContent
    {
        private readonly byte[] data;
        private readonly Action<int> read;
        public CountingContent(byte[] data, Action<int> read) { this.data = data; this.read = read; }
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) { read(data.Length); return stream.WriteAsync(data).AsTask(); }
        protected override bool TryComputeLength(out long length) { length = data.Length; return true; }
        protected override Task<Stream> CreateContentReadStreamAsync() { read(data.Length); return Task.FromResult<Stream>(new MemoryStream(data, writable: false)); }
    }
}
