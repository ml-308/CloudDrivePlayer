using System.Security.Cryptography;
using System.Text;

namespace CloudDrivePlayer.Core;

public sealed class LyricsCache
{
    public async Task<string?> GetOrFetchAsync(string url, string? etag, DateTimeOffset? lastModified, string cacheDirectory, Func<Task<string?>> fetch, CancellationToken cancellationToken = default)
    {
        var identity = url + "\n" + (etag ?? "") + "\n" + lastModified?.ToUniversalTime().ToString("O");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var path = Path.Combine(cacheDirectory, key + ".lrc");
        if (File.Exists(path)) return await File.ReadAllTextAsync(path, cancellationToken);
        var content = await fetch();
        if (content is null) return null;
        Directory.CreateDirectory(cacheDirectory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, content, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { }
            return content;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
