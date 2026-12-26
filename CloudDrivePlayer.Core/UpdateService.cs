using System.Net;
using System.Text.Json;

namespace CloudDrivePlayer.Core;

public sealed class UpdateService
{
    private readonly HttpClient http;
    public UpdateService(HttpMessageHandler? handler = null) => http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
    public async Task<UpdateManifest?> CheckAsync(AppSettings settings, string currentVersion, bool manual, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(settings.UpdateManifestUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect || response.Content.Headers.ContentLength > 256_000) throw new HttpRequestException("更新清单请求失败或返回了不允许的重定向。", null, response.StatusCode);
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            while (body.Length <= 256_000)
            {
                var count = await input.ReadAsync(buffer, cancellationToken);
                if (count == 0) break;
                body.Write(buffer, 0, count);
            }
            if (body.Length > 256_000) return null;
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(body.ToArray(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.ReleasePage) || string.IsNullOrWhiteSpace(manifest.DownloadPage) || string.IsNullOrWhiteSpace(manifest.MinimumSupportedVersion) || string.IsNullOrWhiteSpace(manifest.Changelog) || manifest.PublishedAt is null || manifest.Sha256 is null)
                throw new JsonException("更新清单缺少必填字段。");
            if (!VersionPolicy.IsValid(manifest.Version) || !VersionPolicy.IsValid(manifest.MinimumSupportedVersion)) throw new JsonException("更新清单包含无效的语义化版本号。");
            if (!Uri.TryCreate(manifest.ReleasePage, UriKind.Absolute, out var release) || release.Scheme != Uri.UriSchemeHttps || !Uri.TryCreate(manifest.DownloadPage, UriKind.Absolute, out var download) || download.Scheme != Uri.UriSchemeHttps || manifest.Sha256.Length != 64 || !manifest.Sha256.All(Uri.IsHexDigit)) throw new JsonException("更新清单需要 HTTPS 链接和 SHA-256 哈希。");
            if (!string.IsNullOrWhiteSpace(settings.ManifestCachePath)) await SaveManifestCacheAsync(settings.ManifestCachePath, body.ToArray(), cancellationToken);
            var minSatisfied = !VersionPolicy.IsNewer(manifest.MinimumSupportedVersion, currentVersion);
            return minSatisfied && VersionPolicy.ShouldPrompt(settings, manifest, currentVersion) ? manifest : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            if (!manual) return null;
            throw new InvalidOperationException("更新检查失败：" + ex.Message, ex);
        }
    }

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
