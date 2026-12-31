using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CloudDrivePlayer.Core;

public sealed class UpdateService
{
    private static readonly Uri OfficialReleasesUri = new("https://api.github.com/repos/ml-308/CloudDrivePlayer/releases/latest");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;

    public UpdateService(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CloudDrivePlayer", "0.1.6"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<UpdateManifest?> CheckAsync(AppSettings settings, string currentVersion, bool manual, CancellationToken cancellationToken = default)
    {
        var customManifest = !string.IsNullOrWhiteSpace(settings.UpdateManifestUrl);
        var address = customManifest ? settings.UpdateManifestUrl.Trim() : OfficialReleasesUri.AbsoluteUri;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            if (!manual) return null;
            throw new InvalidOperationException("更新地址必须使用 HTTPS。");
        }

        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect || response.Content.Headers.ContentLength > 256_000) throw new HttpRequestException("更新检查请求失败或返回了不允许的重定向。", null, response.StatusCode);
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            while (body.Length <= 256_000)
            {
                var count = await input.ReadAsync(buffer, cancellationToken);
                if (count == 0) break;
                body.Write(buffer, 0, count);
            }
            if (body.Length > 256_000) throw new JsonException("更新响应超过大小限制。");
            var bytes = body.ToArray();
            var manifest = customManifest ? ParseManifest(bytes) : ParseOfficialRelease(bytes);
            if (!string.IsNullOrWhiteSpace(settings.ManifestCachePath)) await SaveManifestCacheAsync(settings.ManifestCachePath, bytes, cancellationToken);
            return VersionPolicy.ShouldPrompt(settings, manifest, currentVersion) ? manifest : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidOperationException)
        {
            if (!manual) return null;
            throw new InvalidOperationException("更新检查失败：" + ex.Message, ex);
        }
    }

    private static UpdateManifest ParseManifest(byte[] bytes)
    {
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(bytes, JsonOptions);
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.ReleasePage) || string.IsNullOrWhiteSpace(manifest.DownloadPage) || string.IsNullOrWhiteSpace(manifest.MinimumSupportedVersion) || string.IsNullOrWhiteSpace(manifest.Changelog) || manifest.PublishedAt is null || manifest.Sha256 is null)
            throw new JsonException("更新清单缺少必填字段。");
        if (!VersionPolicy.IsValid(manifest.Version) || !VersionPolicy.IsValid(manifest.MinimumSupportedVersion)) throw new JsonException("更新清单包含无效的语义化版本号。");
        if (!IsHttpsUrl(manifest.ReleasePage) || !IsHttpsUrl(manifest.DownloadPage) || manifest.Sha256.Length != 64 || !manifest.Sha256.All(Uri.IsHexDigit)) throw new JsonException("更新清单需要 HTTPS 链接和 SHA-256 哈希。");
        return manifest;
    }

    private static UpdateManifest ParseOfficialRelease(byte[] bytes)
    {
        using var release = JsonDocument.Parse(bytes);
        var root = release.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False || !root.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False)
            throw new JsonException("GitHub Release 不是公开稳定版本。");
        var tag = RequiredString(root, "tag_name");
        var version = tag.StartsWith('v') ? tag[1..] : tag;
        var releasePage = RequiredString(root, "html_url");
        var publishedAt = root.TryGetProperty("published_at", out var published) && published.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(published.GetString(), out var date) ? date : throw new JsonException("GitHub Release 缺少有效发布日期。");
        var changelog = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(body.GetString()) ? body.GetString()! : "CloudDrive Player update";
        if (!VersionPolicy.IsValid(version) || version.Contains('-') || !IsOfficialReleaseUrl(releasePage, tag) || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new JsonException("GitHub Release 包含无效版本或发布地址。");

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String) continue;
            var name = nameElement.GetString()!;
            if (!name.Equals($"CloudDrivePlayer-Setup-{version}-win-x64.exe", StringComparison.Ordinal)) continue;
            var download = RequiredString(asset, "browser_download_url");
            var digest = asset.TryGetProperty("digest", out var digestElement) && digestElement.ValueKind == JsonValueKind.String ? digestElement.GetString() : null;
            if (!IsOfficialAssetUrl(download, tag, name) || digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71 || !digest.AsSpan(7).ToString().All(Uri.IsHexDigit))
                throw new JsonException("GitHub Release 安装包缺少有效 HTTPS 地址或 SHA-256 校验值。");
            return new UpdateManifest(version, releasePage, download, changelog, publishedAt, "0.0.0", digest[7..]);
        }
        throw new JsonException("GitHub Release 中找不到匹配版本的 Windows x64 安装包。");
    }

    private static string RequiredString(JsonElement parent, string property)
    {
        if (parent.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())) return value.GetString()!;
        throw new JsonException($"GitHub Release 缺少 {property} 字段。");
    }

    private static bool IsHttpsUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    private static bool IsOfficialReleaseUrl(string value, string tag) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && uri.Port == 443 && uri.AbsolutePath == $"/ml-308/CloudDrivePlayer/releases/tag/{Uri.EscapeDataString(tag)}" && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
    private static bool IsOfficialAssetUrl(string value, string tag, string name) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && uri.Port == 443 && uri.AbsolutePath == $"/ml-308/CloudDrivePlayer/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(name)}" && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    private static async Task SaveManifestCacheAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = fullPath + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (File.Exists(fullPath)) File.Replace(temporary, fullPath, null);
            else File.Move(temporary, fullPath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
