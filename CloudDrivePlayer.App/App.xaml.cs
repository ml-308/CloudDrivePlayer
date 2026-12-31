using System.Configuration;
using System.Data;
using System.Windows;

namespace CloudDrivePlayer.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemePalette.Apply(Resources, "system", accentName: "forest");
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}