namespace CloudDrivePlayer.Core;

public static class StorageMigrationBatch
{
    public static async Task MigrateAsync(IEnumerable<(string Source, string Destination, bool IsDirectory)> migrations, IProgress<double>? progress = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? commit = null)
    {
        var plan = migrations
            .Select(item => (Source: Path.GetFullPath(item.Source), Destination: Path.GetFullPath(item.Destination), item.IsDirectory))
            .Where(item => !string.Equals(Path.TrimEndingDirectorySeparator(item.Source), Path.TrimEndingDirectorySeparator(item.Destination), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (plan.Select(item => item.Destination).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Length) throw new InvalidOperationException("多个存储项不能迁移到同一路径。");
        for (var i = 0; i < plan.Length; i++)
            for (var j = i + 1; j < plan.Length; j++)
                if (StorageMigrator.IsWithin(plan[i].Destination, plan[j].Destination) || StorageMigrator.IsWithin(plan[j].Destination, plan[i].Destination))
                    throw new InvalidOperationException("迁移目标不能互相嵌套。");

        foreach (var item in plan)
            if (File.Exists(item.Destination) || Directory.Exists(item.Destination)) throw new IOException($"迁移目标必须不存在：{item.Destination}");
        var created = new List<(string Path, bool IsDirectory)>();
        var committed = false;
        try
        {
            for (var i = 0; i < plan.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = plan[i];
                if (item.IsDirectory)
                {
                    if (Directory.Exists(item.Source)) await StorageMigrator.MigrateDirectoryAsync(item.Source, item.Destination, new InlineProgress(value => progress?.Report((i + value) / Math.Max(1, plan.Length))), cancellationToken);
                    else Directory.CreateDirectory(item.Destination);
                    created.Add((item.Destination, true));
                }
                else if (File.Exists(item.Source))
                {
                    await StorageMigrator.MigrateFileAsync(item.Source, item.Destination, cancellationToken);
                    created.Add((item.Destination, false));
                }
            }
            progress?.Report(0.95);
            if (commit is not null) await commit(cancellationToken);
            committed = true;
            progress?.Report(1);
        }
        catch
        {
            if (!committed)
                foreach (var item in created.AsEnumerable().Reverse())
                {
                    if (item.IsDirectory && Directory.Exists(item.Path)) Directory.Delete(item.Path, true);
                    else if (File.Exists(item.Path)) File.Delete(item.Path);
                }
            throw;
        }
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
