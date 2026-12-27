using CloudDrivePlayer.Core;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace CloudDrivePlayer.App;

public partial class WebDavFolderPickerWindow : Window
{
    private sealed record DirectoryEntry(string Name, string Path, Uri Uri);

    private readonly WebDavClient client;
    private readonly string serverPath;
    private readonly string language;
    private readonly ObservableCollection<DirectoryEntry> directories = new();
    private Uri currentUri;
    private string currentPath;

    public string SelectedPath { get; private set; }

    public WebDavFolderPickerWindow(AppSettings settings, string password, string language, string initialPath = "/")
    {
        InitializeComponent();
        this.language = language;
        serverPath = Uri.UnescapeDataString(new Uri(settings.ServerUrl.TrimEnd('/') + "/").AbsolutePath).TrimEnd('/');
        client = new WebDavClient(settings, password);
        currentPath = NormalizePath(initialPath);
        currentUri = ResolvePath(currentPath);
        SelectedPath = currentPath;
        DirectoryList.ItemsSource = directories;
        Loaded += async (_, _) => { FitToWorkArea(); await LoadCurrentDirectoryAsync(); };
        Closed += (_, _) => client.Dispose();
        ApplyLanguage();
    }

    private string T(string text) => Localization.Translate(text, language);

    private void ApplyLanguage()
    {
        Localization.Apply(this, language);
        UpButton.Content = T("上一级");
        RefreshButton.Content = T("重新加载");
        EmptyText.Text = T("目录为空");
        CancelButton.Content = T("取消");
        SelectButton.Content = T("选择此目录");
    }

    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 16);
        Height = Math.Min(Height, area.Height - 16);
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    private static string NormalizePath(string path)
    {
        if (path.Contains('\\') || path.Contains('?') || path.Contains('#')) throw new ArgumentException("WebDAV 路径不能包含反斜杠、查询或片段。", nameof(path));
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => Uri.UnescapeDataString(segment) is "." or "..")) throw new ArgumentException("WebDAV 路径不能包含路径回退。", nameof(path));
        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments) + "/";
    }

    private Uri ResolvePath(string path)
    {
        var normalized = NormalizePath(path);
        if (normalized == "/") return client.Root;
        var escapedSegments = normalized.Trim('/').Split('/').Select(Uri.EscapeDataString);
        return new Uri(client.Root, string.Join('/', escapedSegments) + "/");
    }

    private string DisplayPath(Uri uri)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (!string.IsNullOrEmpty(serverPath) && path.StartsWith(serverPath, StringComparison.OrdinalIgnoreCase)) path = path[serverPath.Length..];
        return NormalizePath(path);
    }

    private async Task LoadCurrentDirectoryAsync()
    {
        try
        {
            RefreshButton.IsEnabled = false;
            UpButton.IsEnabled = currentUri != client.Root;
            PathText.Text = currentPath;
            directories.Clear();
            foreach (var resource in await client.PropFindAsync(currentUri))
            {
                if (!resource.IsCollection) continue;
                var uri = client.ResolveHref(resource.Href);
                if (uri == currentUri) continue;
                directories.Add(new DirectoryEntry(Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath.TrimEnd('/'))), DisplayPath(uri), uri));
            }
            EmptyText.Visibility = directories.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, T("连接测试失败"), MessageBoxButton.OK, MessageBoxImage.Warning);
            EmptyText.Text = ex.Message;
            EmptyText.Visibility = Visibility.Visible;
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private async void DirectoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DirectoryList.SelectedItem is not DirectoryEntry entry) return;
        currentUri = entry.Uri;
        currentPath = entry.Path;
        SelectedPath = currentPath;
        await LoadCurrentDirectoryAsync();
    }

    private async void UpButton_Click(object sender, RoutedEventArgs e)
    {
        if (currentUri == client.Root) return;
        var parentUri = new Uri(currentUri, "../");
        if (parentUri.AbsolutePath.TrimEnd('/') == client.Root.AbsolutePath.TrimEnd('/')) parentUri = client.Root;
        currentUri = parentUri;
        currentPath = DisplayPath(currentUri);
        SelectedPath = currentPath;
        await LoadCurrentDirectoryAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await LoadCurrentDirectoryAsync();

    private void SelectButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedPath = currentPath;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
