using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using TaikoDiveLauncher.Services;

namespace TaikoDiveLauncher;

public partial class App : Application
{
    public static MainWindow MainWindow { get; private set; } = null!;

    public LauncherContext Context { get; } = new();

    // Keep only the most recent decoded home thumbnail across page instances.
    internal (string Key, BitmapImage Image)? HomeDonPreview { get; set; }
    internal Dictionary<int, (string Key, BitmapImage Image)> ProfileDonPreviews { get; } = [];

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (LauncherUpdateService.TryParseApplyCommand(Environment.GetCommandLineArgs(), out PendingUpdateCommand? command))
        {
            await LauncherUpdateService.ApplyPendingUpdateAsync(command!);
            Exit();
            return;
        }

        await Context.InitializeAsync();
        MainWindow = new MainWindow();
        MainWindow.Activate();
        _ = LauncherUpdateService.CleanupStagedUpdatesAsync();

        if (!UpdateDeadline.Default.HasEnded && !string.Equals(
                Environment.GetEnvironmentVariable("TAIKODIVE_LAUNCHER_DISABLE_UPDATE_CHECK"),
                "1",
                StringComparison.Ordinal))
        {
            _ = Context.Updates.CheckAsync();
            _ = Context.GameUpdates.CheckAsync();
            _ = Context.AssetUpdates.CheckAsync();
        }
    }
}
