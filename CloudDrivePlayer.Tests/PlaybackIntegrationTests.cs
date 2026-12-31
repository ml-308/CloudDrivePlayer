using System.Net;
using System.Net.Http.Headers;
using CloudDrivePlayer.Core;

internal static class PlaybackIntegrationTests
{
    internal static async Task RangeProxyAsync()
    {
        const int size = 2_200_000;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var upstream = new RangeFixture(size);
        using var dav = new WebDavClient(new AppSettings { ServerUrl = "https://example.invalid", RootPath = "/music", RetryCount = 0 }, handler: upstream);
        var proxy = new StreamProxy(dav, retries: 1, upstreamTimeout: TimeSpan.FromSeconds(2));
        await using (proxy)
        {
            Assert(proxy.BaseUri.Port == 0, "listener remains lazy");
            Assert(!new AppSettings().EnableLocalRangeOutput, "the shareable listener is opt-in");
            await proxy.StartAsync().WaitAsync(token);
            await proxy.StartAsync().WaitAsync(token);
            await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => proxy.StartAsync(), token))).WaitAsync(token);
            Assert(proxy.BaseUri.Port > 0, "concurrent idempotent starts must keep one active listener");
            var url = proxy.StreamUri("sample", new Uri("https://example.invalid/music/sample.wav"), size);
            Assert(url.IsLoopback && url.Port > 0 && url.Query.Length == 0 && url.AbsolutePath.EndsWith(".wav", StringComparison.Ordinal), "grants must be opaque playable loopback URLs");
            using var http = new HttpClient();
            using (var request = new HttpRequestMessage(HttpMethod.Head, url))
            using (var response = await http.SendAsync(request, token))
                Assert(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength == size && upstream.Requests == 0, "HEAD must not download the source");
            using (var request = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(113, null) } })
            using (var response = await http.SendAsync(request, token))
            {
                var bytes = await response.Content.ReadAsByteArrayAsync(token);
                Assert(response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == 113 && bytes.Length == size - 113 && bytes.Select((b, i) => b == (byte)((i + 113) % 251)).All(valid => valid), "open-ended seek must preserve all requested bytes");
                Assert(upstream.Requests == 4 && upstream.MaximumChunk <= 1024 * 1024, "one transient retry and three bounded chunks expected");
            }
            using (var request = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(size, null) } })
            using (var response = await http.SendAsync(request, token))
                Assert(response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && response.Content.Headers.ContentRange?.Length == size, "invalid seek must return size without another GET");
            using var forged = await http.GetAsync(new Uri(proxy.BaseUri, "stream/unknown.wav"), token);
            Assert(forged.StatusCode == HttpStatusCode.NotFound && upstream.Requests == 4, "unissued grant must not hit upstream");
            await Task.WhenAll(proxy.DisposeAsync().AsTask(), proxy.DisposeAsync().AsTask());
            await AssertThrowsAsync<ObjectDisposedException>(() => proxy.StartAsync(), "restart after disposal must fail predictably");
            await StartDisposeRaceAsync(token);
        }
    }

    private static async Task StartDisposeRaceAsync(CancellationToken token)
    {
        var upstream = new RangeFixture(1024);
        using var dav = new WebDavClient(new AppSettings { ServerUrl = "https://example.invalid", RootPath = "/music" }, handler: upstream);
        for (var iteration = 0; iteration < 128; iteration++)
        {
            var proxy = new StreamProxy(dav);
            using var start = new ManualResetEventSlim(false);
            var starts = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                start.Wait(token);
                try { await proxy.StartAsync(); }
                catch (ObjectDisposedException) { }
            }, token)).ToArray();
            start.Set();
            var disposal = Task.Run(async () =>
            {
                await Task.Yield();
                await proxy.DisposeAsync();
            }, token);
            await Task.WhenAll(starts.Append(disposal)).WaitAsync(token);
            await AssertThrowsAsync<ObjectDisposedException>(() => proxy.StartAsync(), "start racing disposal must end in a disposed state");
            await proxy.DisposeAsync();
        }
    }

    private static void Assert(bool condition, string detail) { if (!condition) throw new InvalidOperationException(detail); }
    private static async Task AssertThrowsAsync<T>(Func<Task> action, string detail) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException(detail);
    }

    private sealed class RangeFixture(int size) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public long MaximumChunk { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var range = request.Headers.Range!.Ranges.Single();
            var start = range.From!.Value;
            var end = range.To!.Value;
            MaximumChunk = Math.Max(MaximumChunk, end - start + 1);
            if (++Requests == 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var data = new byte[end - start + 1];
            for (var i = 0; i < data.Length; i++) data[i] = (byte)((i + start) % 251);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(data) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, size);
            return Task.FromResult(response);
        }
    }
}
