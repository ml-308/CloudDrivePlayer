using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace CloudDrivePlayer.Core;

public sealed class WebDavClient : IDisposable
{
    private static readonly XNamespace Dav = "DAV:";
    private readonly HttpClient http;
    private readonly int retries;
    private readonly HashSet<string> visitedHosts;
    public Uri Root { get; }

    public WebDavClient(AppSettings settings, string? password = null, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var server) || server.Scheme is not ("http" or "https")) throw new ArgumentException("WebDAV 地址必须是 HTTP 或 HTTPS。", nameof(settings));
        var rootPath = settings.RootPath.Trim('/');
        if (settings.RootPath.Contains('\\') || settings.RootPath.Contains('?') || settings.RootPath.Contains('#') || rootPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => Uri.UnescapeDataString(segment) is "." or "..")) throw new ArgumentException("WebDAV 根目录不能包含路径回退、查询或片段。", nameof(settings));
        Root = new Uri(server.ToString().TrimEnd('/') + "/" + (rootPath.Length == 0 ? "" : rootPath + "/"));
        if ((!string.IsNullOrEmpty(settings.Username) || password is not null) && Root.Scheme != Uri.UriSchemeHttps && !IPAddress.IsLoopback(IPAddress.TryParse(Root.Host, out var rootIp) ? rootIp : IPAddress.None) && !string.Equals(Root.Host, "localhost", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("远程 WebDAV 使用账号时必须通过 HTTPS 传输。 ");
        retries = Math.Clamp(settings.RetryCount, 0, 5);
        visitedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Root.Host };
        var effectiveHandler = handler ?? new HttpClientHandler { PreAuthenticate = false, AllowAutoRedirect = false };
        http = new HttpClient(effectiveHandler) { Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 180)) };
        if (!string.IsNullOrEmpty(settings.Username) || password is not null)
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.Username + ":" + (password ?? "")));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
    }

    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) =>
        (await PropFindAsync(Root, cancellationToken)).Count > 0;

    public async Task<IReadOnlyList<DavResource>> PropFindAsync(Uri directory, CancellationToken cancellationToken = default)
    {
        const string body = "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/><d:getetag/><d:getcontenttype/></d:prop></d:propfind>";
        using var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), directory);
        request.Headers.TryAddWithoutValidation("Depth", "1");
        request.Content = new StringContent(body, Encoding.UTF8, "application/xml");
        using var response = await SendWithRetryAsync(request, cancellationToken);
        if (response.StatusCode is not (HttpStatusCode.MultiStatus or HttpStatusCode.OK)) throw new HttpRequestException($"WebDAV PROPFIND 返回 {(int)response.StatusCode} {response.ReasonPhrase}。");
        if (response.Content.Headers.ContentLength is > 16_000_000) throw new InvalidDataException("WebDAV 目录响应超出 16 MB 限制。");
        await using var xmlStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var limited = new MemoryStream();
        var xmlBuffer = new byte[16384];
        while (limited.Length <= 16_000_000)
        {
            var read = await xmlStream.ReadAsync(xmlBuffer, cancellationToken);
            if (read == 0) break;
            limited.Write(xmlBuffer, 0, read);
        }
        if (limited.Length > 16_000_000) throw new InvalidDataException("WebDAV 目录响应超出 16 MB 限制。");
        limited.Position = 0;
        var document = XDocument.Load(limited, LoadOptions.None);
        var result = new List<DavResource>();
        foreach (var item in document.Descendants(Dav + "response"))
        {
            var href = item.Element(Dav + "href")?.Value;
            if (string.IsNullOrWhiteSpace(href)) continue;
            var prop = item.Descendants(Dav + "prop").FirstOrDefault();
            var collection = prop?.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null;
            long.TryParse(prop?.Element(Dav + "getcontentlength")?.Value, out var size);
            DateTimeOffset? modified = DateTimeOffset.TryParse(prop?.Element(Dav + "getlastmodified")?.Value, out var parsed) ? parsed : null;
            result.Add(new DavResource(href, collection, size, modified, prop?.Element(Dav + "getetag")?.Value, prop?.Element(Dav + "getcontenttype")?.Value));
        }
        return result;
    }

    public Uri ResolveHref(string href)
    {
        var candidate = Uri.TryCreate(href, UriKind.Absolute, out var absolute)
            ? absolute
            : href.StartsWith('/')
                ? new Uri(Root.GetLeftPart(UriPartial.Authority) + href)
                : new Uri(Root, href);
        var rootPath = Uri.UnescapeDataString(Root.AbsolutePath);
        var resourcePath = Uri.UnescapeDataString(candidate.AbsolutePath);
        if (!string.Equals(candidate.Host, Root.Host, StringComparison.OrdinalIgnoreCase) || candidate.Port != Root.Port || candidate.Scheme != Root.Scheme || !resourcePath.StartsWith(rootPath, StringComparison.Ordinal))
            throw new InvalidDataException("WebDAV 响应包含超出配置服务器或曲库根目录范围的资源地址。");
        return candidate;
    }

    public async Task<byte[]?> ReadAudioHeaderAsync(Uri uri, CancellationToken cancellationToken = default) => await ReadBoundedRangeAsync(uri, 0, 262143, 262144, cancellationToken);

    public async Task<byte[]?> ReadAudioTailAsync(Uri uri, long size, CancellationToken cancellationToken = default)
    {
        if (size < 128) return null;
        return await ReadBoundedRangeAsync(uri, Math.Max(0, size - 4096), size - 1, (int)Math.Min(4096, size), cancellationToken);
    }

    public async Task<byte[]?> ReadBoundedRangeAsync(Uri uri, long start, long end, int maximumBytes, CancellationToken cancellationToken = default)
    {
        if (start < 0 || end < start || maximumBytes <= 0 || end - start + 1 > maximumBytes) throw new ArgumentOutOfRangeException(nameof(start));
        using var response = await OpenStreamAsync(uri, $"bytes={start}-{end}", cancellationToken);
        if (response.StatusCode != HttpStatusCode.PartialContent) return null;
        var contentRange = response.Content.Headers.ContentRange;
        if (contentRange is null || !string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || contentRange.From != start || contentRange.To != end || response.Content.Headers.ContentLength is long length && length != end - start + 1) return null;
        if (contentRange.Length is long totalLength && end >= totalLength) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream((int)(end - start + 1));
        var buffer = new byte[8192];
        while (output.Length < maximumBytes)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maximumBytes - output.Length)), cancellationToken);
            if (count == 0) break;
            output.Write(buffer, 0, count);
        }
        return output.Length == end - start + 1 ? output.ToArray() : null;
    }

    public async Task<string?> ReadLyricsAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await SendWithRetryAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 2_000_000) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (output.Length <= 2_000_000)
        {
            var count = await stream.ReadAsync(buffer, cancellationToken);
            if (count == 0) break;
            output.Write(buffer, 0, count);
        }
        return output.Length > 2_000_000 ? null : LrcParser.Decode(output.ToArray());
    }

    public async Task<HttpResponseMessage> OpenStreamAsync(Uri uri, string? range, CancellationToken cancellationToken)
    {
        var rootPath = Uri.UnescapeDataString(Root.AbsolutePath);
        var resourcePath = Uri.UnescapeDataString(uri.AbsolutePath);
        if (uri.Scheme != Root.Scheme || !string.Equals(uri.Host, Root.Host, StringComparison.OrdinalIgnoreCase) || uri.Port != Root.Port || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) || !resourcePath.StartsWith(rootPath, StringComparison.Ordinal)) throw new InvalidDataException("拒绝代理 WebDAV 根目录以外的地址。");
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(range))
        {
            if (!RangeHeaderValue.TryParse(range, out var parsed) || !string.Equals(parsed.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || parsed.Ranges.Count != 1) throw new ArgumentException("只支持单个有效的 HTTP 字节范围。", nameof(range));
            request.Headers.Range = parsed;
        }
        try { return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch { request.Dispose(); throw; }
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(HttpRequestMessage original, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(original.Method, original.RequestUri);
            foreach (var header in original.Headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (original.Content is not null)
            {
                request.Content = new ByteArrayContent(await original.Content.ReadAsByteArrayAsync(cancellationToken));
                foreach (var header in original.Content.Headers) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            try
            {
                var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)response.StatusCode < 500 || attempt >= retries) return response;
                response.Dispose();
            }
            catch (HttpRequestException) when (attempt < retries) { }
            if (attempt < retries) await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1)), cancellationToken);
        }
    }

    public void Dispose() => http.Dispose();
}
