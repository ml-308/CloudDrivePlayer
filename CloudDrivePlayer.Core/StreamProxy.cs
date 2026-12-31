using System.Net;
using System.Net.Sockets;

namespace CloudDrivePlayer.Core;

public sealed class StreamProxy : IAsyncDisposable
{
    private readonly WebDavClient webDav;
    private readonly HttpListener listener = new();
    private readonly CancellationTokenSource stop = new();
    private Task loop = Task.CompletedTask;
    private readonly int requestedPort;
    private readonly int retries;
    private readonly TimeSpan upstreamTimeout;
    private readonly object grantLock = new();
    private readonly object lifecycleLock = new();
    private Task? disposeTask;
    private readonly Dictionary<string, (Uri Source, long Size)> grants = new(StringComparer.Ordinal);
    private readonly Queue<string> grantOrder = new();
    private readonly SemaphoreSlim requestSlots = new(8, 8);
    private readonly HashSet<Task> activeRequests = new();
    private bool disposed;
    public Uri BaseUri { get; private set; }
    private bool isStarted;

    public StreamProxy(WebDavClient webDav, int port = 0, int retries = 0, TimeSpan? upstreamTimeout = null)
    {
        this.webDav = webDav;
        if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        requestedPort = port;
        this.retries = Math.Clamp(retries, 0, 5);
        this.upstreamTimeout = upstreamTimeout ?? TimeSpan.FromSeconds(30);
        BaseUri = new Uri($"http://127.0.0.1:{port}/");
    }

    /// <summary>Bind only when explicitly activated for playback/output.</summary>
    public Task StartAsync()
    {
        lock (lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (isStarted) return Task.CompletedTask;
            for (var attempt = 0; ; attempt++)
            {
                var port = requestedPort == 0 ? ReservePort() : requestedPort;
                BaseUri = new Uri($"http://127.0.0.1:{port}/");
                listener.Prefixes.Clear();
                listener.Prefixes.Add(BaseUri.AbsoluteUri);
                try { listener.Start(); break; }
                catch (HttpListenerException) when (requestedPort == 0 && attempt < 2) { }
            }
            isStarted = true;
            loop = AcceptAsync();
            return Task.CompletedTask;
        }
    }

    private static int ReservePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); return port;
    }

    public Uri StreamUri(string id, Uri remote, long size)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!listener.IsListening) throw new InvalidOperationException("The Range listener has not started.");
        if (size <= 0) throw new InvalidDataException("A seekable audio stream requires a known positive size.");
        var source = webDav.ResolveHref(remote.AbsoluteUri);
        if (!string.IsNullOrEmpty(source.UserInfo) || !string.IsNullOrEmpty(source.Fragment)) throw new InvalidDataException("Unexpected stream URL.");
        var extension = Path.GetExtension(source.AbsolutePath);
        if (extension.Length > 8 || extension.Skip(1).Any(ch => !char.IsAsciiLetterOrDigit(ch))) extension = "";
        var path = "/stream/" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) + extension;
        lock (grantLock)
        {
            if (grants.Count >= 64) grants.Remove(grantOrder.Dequeue());
            grants.Add(path, (source, size));
            grantOrder.Enqueue(path);
        }
        return new Uri(BaseUri, path);
    }

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException) when (stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            activeRequests.RemoveWhere(task => task.IsCompleted);
            activeRequests.Add(HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var slot = false;
        try
        {
            (Uri Source, long Size) grant;
            lock (grantLock)
            {
                if (!IPAddress.IsLoopback(context.Request.RemoteEndPoint?.Address ?? IPAddress.None) ||
                    !grants.TryGetValue(context.Request.Url?.AbsolutePath ?? "", out grant))
                { context.Response.StatusCode = 404; return; }
            }
            var (source, size) = grant;
            if (context.Request.HttpMethod is not ("GET" or "HEAD")) { context.Response.StatusCode = 405; return; }
            var suppliedRange = context.Request.Headers["Range"];
            var partial = !string.IsNullOrWhiteSpace(suppliedRange);
            long start = 0, end = size - 1;
            if (partial)
            {
                if (!System.Net.Http.Headers.RangeHeaderValue.TryParse(suppliedRange, out var range) ||
                    !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || range.Ranges.Count != 1)
                { RejectRange(context.Response, size); return; }
                var requested = range.Ranges.Single();
                if (requested.From is long from) { start = from; end = Math.Min(requested.To ?? end, end); }
                else if (requested.To is long suffix && suffix > 0) start = Math.Max(0, size - suffix);
                else { RejectRange(context.Response, size); return; }
                if (start >= size || end < start) { RejectRange(context.Response, size); return; }
            }

            context.Response.StatusCode = partial ? 206 : 200;
            context.Response.ContentType = ContentTypeFor(source);
            context.Response.ContentLength64 = end - start + 1;
            context.Response.AddHeader("Accept-Ranges", "bytes");
            if (partial) context.Response.AddHeader("Content-Range", $"bytes {start}-{end}/{size}");
            if (context.Request.HttpMethod == "HEAD") return;
            slot = requestSlots.Wait(0);
            if (!slot) { context.Response.StatusCode = 503; context.Response.ContentLength64 = 0; return; }

            // Retry a bounded complete chunk before writing any bytes of it.
            const int chunkSize = 1024 * 1024;
            for (var offset = start; offset <= end;)
            {
                var chunkEnd = offset + Math.Min(end - offset, chunkSize - 1);
                var chunk = await ReadChunkAsync(source, offset, chunkEnd, size).ConfigureAwait(false);
                try { await context.Response.OutputStream.WriteAsync(chunk, stop.Token).ConfigureAwait(false); }
                catch (HttpListenerException) { return; }
                offset = chunkEnd + 1;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch { context.Response.Abort(); }
        finally { if (slot) requestSlots.Release(); try { context.Response.Close(); } catch { } }
    }

    private static void RejectRange(HttpListenerResponse response, long size)
    {
        response.StatusCode = 416;
        response.AddHeader("Content-Range", $"bytes */{size}");
    }

    private async Task<byte[]> ReadChunkAsync(Uri source, long start, long end, long size)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(upstreamTimeout);
            try
            {
                using var response = await webDav.OpenStreamAsync(source, $"bytes={start}-{end}", timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new HttpRequestException("Temporary WebDAV playback failure.");
                if (!HasExpectedRange(response, start, end, size)) throw new InvalidDataException("Unexpected WebDAV byte range.");
                await using var upstream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                var chunk = new byte[(int)(end - start + 1)];
                await upstream.ReadExactlyAsync(chunk, timeout.Token).ConfigureAwait(false);
                return chunk;
            }
            catch (Exception ex) when (!stop.IsCancellationRequested && attempt < retries && ex is (OperationCanceledException or HttpRequestException or IOException) && ex is not InvalidDataException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), stop.Token).ConfigureAwait(false);
            }
        }
    }

    internal static bool HasExpectedRange(HttpResponseMessage response, long start, long end, long size)
    {
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentLength is long length && length != end - start + 1) return false;
        var contentRange = response.Content.Headers.ContentRange;
        return contentRange is not null && string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase) && contentRange.From == start && contentRange.To == end && contentRange.Length == size;
    }

    internal static async Task CopyExactlyAsync(Stream source, Stream destination, long length, CancellationToken cancellationToken)
    {
        var buffer = new byte[65536];
        while (length > 0)
        {
            var count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), cancellationToken);
            if (count == 0) throw new EndOfStreamException("WebDAV 响应在声明的字节范围结束前中断。");
            await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            length -= count;
        }
    }

    private static string ContentTypeFor(Uri source) => Path.GetExtension(source.AbsolutePath).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg", ".flac" => "audio/flac", ".m4a" => "audio/mp4", ".aac" => "audio/aac", ".wav" => "audio/wav", ".ogg" => "audio/ogg", ".opus" => "audio/ogg", _ => "application/octet-stream"
    };

    public ValueTask DisposeAsync()
    {
        lock (lifecycleLock)
        {
            if (disposeTask is not null) return new ValueTask(disposeTask);
            disposed = true;
            stop.Cancel();
            listener.Close();
            disposeTask = DisposeCoreAsync(loop);
            return new ValueTask(disposeTask);
        }
    }

    private async Task DisposeCoreAsync(Task acceptLoop)
    {
        try { await acceptLoop.ConfigureAwait(false); await Task.WhenAll(activeRequests).ConfigureAwait(false); }
        finally { requestSlots.Dispose(); stop.Dispose(); }
    }
}
