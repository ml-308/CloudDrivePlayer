using System.Security.Cryptography;

namespace CloudDrivePlayer.Core;

/// <summary>Stores small raw image payloads under a safe relative SHA-256 key.</summary>
public static class ArtworkCache
{
    public static string? Put(string directory, ReadOnlySpan<byte> bytes, int maximumBytes)
    {
        if (maximumBytes <= 0 || bytes.Length == 0 || bytes.Length > maximumBytes) return null;
        var key = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Directory.CreateDirectory(directory);
        var target = GetPath(directory, key);
        if (!File.Exists(target))
        {
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, bytes.ToArray()); File.Move(temp, target, true); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return key;
    }

    public static string GetPath(string directory, string key)
    {
        if (key.Length != 64 || key.Any(ch => !Uri.IsHexDigit(ch))) throw new ArgumentException("Invalid cover cache key", nameof(key));
        return Path.Combine(directory, key.ToLowerInvariant() + ".img");
    }

    public static bool Contains(string directory, string? key, int maximumBytes)
    {
        if (key is null) return false;
        try { var path = GetPath(directory, key); if (!File.Exists(path)) return false; var length = new FileInfo(path).Length; return length > 0 && length <= maximumBytes; }
        catch (ArgumentException) { return false; }
    }
}
