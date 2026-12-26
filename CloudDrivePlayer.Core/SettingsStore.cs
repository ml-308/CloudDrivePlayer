using System.Text.Json;

namespace CloudDrivePlayer.Core;

public sealed class SettingsStore
{
    private readonly string path;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public SettingsStore(string path) => this.path = path;
    public async Task<AppSettings> LoadAsync()
    {
        if (!File.Exists(path)) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(path)) ?? new AppSettings(); }
        catch (JsonException) { return new AppSettings(); }
    }
    public async Task SaveAsync(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(settings, Options));
        if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
    }
}
