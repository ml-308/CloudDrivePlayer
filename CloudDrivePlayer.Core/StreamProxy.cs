using System.Net;
using System.Net.Sockets;

namespace CloudDrivePlayer.Core;

public sealed class StreamProxy : IAsyncDisposable
{
    private readonly WebDavClient webDav;
    private readonly HttpListener listener = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private readonly string accessToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    public Uri BaseUri { get; }

    public StreamProxy(WebDavClient webDav)
    {
        this.webDav = webDav;
        var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        BaseUri = new Uri($"http://127.0.0.1:{port}/");
        listener.Prefixes.Add(BaseUri.AbsoluteUri);
        listener.Start();
        loop = AcceptAsync();
    }

    public Uri StreamUri(string id, Uri remote, long size) => new(BaseUri, $"stream/{Uri.EscapeDataString(id)}?token={accessToken}&size={size}&source={Uri.EscapeDataString(remote.AbsoluteUri)}");

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (HttpListenerException) when (stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            _ = HandleAsync(context);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            if (!IPAddress.IsLoopback(context.Request.RemoteEndPoint?.Address ?? IPAddress.None) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(context.Request.QueryString["token"] ?? ""), System.Text.Encoding.ASCII.GetBytes(accessToken)) || !Uri.TryCreate(context.Request.QueryString["source"], UriKind.Absolute, out var source) || !string.IsNullOrEmpty(source.UserInfo) || !string.IsNullOrEmpty(source.Fragment))
            {
                context.Response.StatusCode = 400;
                return;
            }
            if (!long.TryParse(context.Request.QueryString["size"], out var size) || size <= 0) { context.Response.StatusCode = 502; return; }
            var suppliedRange = context.Request.Headers["Range"];
            if (string.IsNullOrWhiteSpace(suppliedRange))
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = ContentTypeFor(source);
                context.Response.ContentLength64 = size;
                context.Response.AddHeader("Accept-Ranges", "bytes");
                for (long start = 0; start < size; start += 1024 * 1024)
                {
                    var end = Math.Min(size - 1, start + 1024 * 1024 - 1);
                    using var chunk = await webDav.OpenStreamAsync(source, $"bytes={start}-{end}", stop.Token);
                    if (!HasExpectedRange(chunk, start, end, size)) { context.Response.Abort(); return; }
                    await using var chunkStream = await chunk.Content.ReadAsStreamAsync(stop.Token);
                    await CopyExactlyAsync(chunkStream, context.Response.OutputStream, end - start + 1, stop.Token);
                }
                return;
            }
            if (!System.Net.Http.Headers.RangeHeaderValue.TryParse(suppliedRange, out var requestRange) || requestRange.Ranges.Count != 1) { context.Response.StatusCode = 416; return; }
            var requested = requestRange.Ranges.Single();
            long rangeStart;
            long rangeEnd;
            if (requested.From is long from)
            {
                rangeStart = from;
                rangeEnd = requested.To is long to ? Math.Min(to, size - 1) : size - 1;
            }
            else if (requested.To is long suffixLength && suffixLength > 0)
            {
                rangeStart = Math.Max(0, size - suffixLength);
                rangeEnd = size - 1;
            }
            else { context.Response.StatusCode = 416; return; }
            if (rangeStart < 0 || rangeStart >= size || rangeEnd < rangeStart || rangeEnd - rangeStart >= 64 * 1024 * 1024) { context.Response.StatusCode = 416; return; }
            using var response = await webDav.OpenStreamAsync(source, $"bytes={rangeStart}-{rangeEnd}", stop.Token);
            if (!HasExpectedRange(response, rangeStart, rangeEnd, size)) { context.Response.StatusCode = response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ? 416 : 502; return; }
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers)
                if (header.Key.Equals("Accept-Ranges", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Content-Range", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("ETag", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase))
                    context.Response.Headers[header.Key] = string.Join(",", header.Value);
            foreach (var header in response.Content.Headers)
                if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Content-Range", StringComparison.OrdinalIgnoreCase))
                    context.Response.Headers[header.Key] = string.Join(",", header.Value);
            await using var responseStream = await response.Content.ReadAsStreamAsync(stop.Token);
            await CopyExactlyAsync(responseStream, context.Response.OutputStream, rangeEnd - rangeStart + 1, stop.Token);
        }
        catch (OperationCanceledException) { }
        catch { context.Response.StatusCode = 502; }
        finally { try { context.Response.Close(); } catch { } }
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

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        listener.Close();
        try { await loop; } catch { }
        stop.Dispose();
    }
}
