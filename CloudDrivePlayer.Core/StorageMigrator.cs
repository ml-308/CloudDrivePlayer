namespace CloudDrivePlayer.Core;

public static class StorageMigrator
{
    public static async Task MigrateDirectoryAsync(string source, string destination, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
        if (IsWithin(to, from) || IsWithin(from, to)) throw new InvalidOperationException("源和目标目录不能互相嵌套。");
        if (!Directory.Exists(from)) throw new DirectoryNotFoundException(from);
        if (File.Exists(to) || Directory.Exists(to)) throw new IOException("迁移目标必须不存在；为保护已有文件，不会覆盖目标目录。");
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToArray();
        var requiredBytes = files.Sum(file => new FileInfo(file).Length);
        var parent = Path.GetDirectoryName(to)!;
        Directory.CreateDirectory(parent);
        var drive = new DriveInfo(Path.GetPathRoot(to)!);
        if (drive.AvailableFreeSpace < requiredBytes) throw new IOException($"迁移空间不足：需要 {requiredBytes} 字节，可用 {drive.AvailableFreeSpace} 字节。");
        var probe = Path.Combine(parent, ".cdp-write-test-" + Guid.NewGuid().ToString("N"));
        try { using (File.Create(probe)) { } } finally { if (File.Exists(probe)) File.Delete(probe); }
        var stage = to + ".migrating-" + Guid.NewGuid().ToString("N");
        var committed = false;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.CreateDirectory(stage);
        try
        {
            for (var i = 0; i < files.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(from, files[i]);
                var target = Path.Combine(stage, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using (var input = new FileStream(files[i], FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
                await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    await input.CopyToAsync(output, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                }
                var sourceHash = await HashFileAsync(files[i], cancellationToken);
                var targetHash = await HashFileAsync(target, cancellationToken);
                if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(sourceHash, targetHash)) throw new IOException($"迁移 SHA-256 校验失败：{relative}");
                progress?.Report(files.Length == 0 ? 1 : (i + 1d) / files.Length);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stage, to);
            committed = true;
        }
        catch
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            if (committed && Directory.Exists(to)) Directory.Delete(to, true);
            throw;
        }
    }

    public static async Task MigrateFileAsync(string source, string destination, CancellationToken cancellationToken = default)
    {
        var from = Path.GetFullPath(source);
        var to = Path.GetFullPath(destination);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
        if (!File.Exists(from)) return;
        if (File.Exists(to) || Directory.Exists(to)) throw new IOException("迁移目标文件已存在，不会覆盖目标数据。");
        var parent = Path.GetDirectoryName(to)!;
        Directory.CreateDirectory(parent);
        var requiredBytes = new FileInfo(from).Length;
        var drive = new DriveInfo(Path.GetPathRoot(to)!);
        if (drive.AvailableFreeSpace < requiredBytes) throw new IOException($"迁移空间不足：需要 {requiredBytes} 字节，可用 {drive.AvailableFreeSpace} 字节。");
        var probe = Path.Combine(parent, ".cdp-write-test-" + Guid.NewGuid().ToString("N"));
        try { using (File.Create(probe)) { } } finally { if (File.Exists(probe)) File.Delete(probe); }
        var stage = to + ".migrating-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            var sourceHash = await HashFileAsync(from, cancellationToken);
            var targetHash = await HashFileAsync(stage, cancellationToken);
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(sourceHash, targetHash)) throw new IOException("文件迁移 SHA-256 校验失败。");
            File.Move(stage, to);
        }
        catch { if (File.Exists(stage)) File.Delete(stage); throw; }
    }

    public static bool IsWithin(string path, string parent)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(path));
        return relative != "." && !Path.IsPathRooted(relative) && !relative.Equals("..", StringComparison.Ordinal) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static async Task<byte[]> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        return await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken);
    }
}
