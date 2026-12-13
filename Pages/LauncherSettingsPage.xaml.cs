using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TaikoDiveLauncher.Models;
using TaikoDiveLauncher.Services;

namespace TaikoDiveLauncher.Pages;

public sealed partial class LauncherSettingsPage : Page, IUnsavedChangesAware
{
    private bool _isLoading;
    private bool _preferencesBusy;
    public bool PreferencesBusy => _preferencesBusy || AppInstance.Context.PreferenceTransitions.IsBusy;
    public bool HasUnsavedChanges => AppInstance.Context.HasUnsavedPreferenceEdits;
    public string UnsavedChangesName => "ランチャー設定";

    private App AppInstance => (App)Application.Current;

    public LauncherSettingsPage()
    {
        InitializeComponent();
        Loaded += LauncherSettingsPage_Loaded;
        Unloaded += LauncherSettingsPage_Unloaded;
    }

    private void LauncherSettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoading = true;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) _motionSettings.AnimationsEnabledChanged -= MotionSettings_Changed;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) _motionSettings.AnimationsEnabledChanged += MotionSettings_Changed;
        CloseAfterLaunchSwitch.IsOn = AppInstance.Context.Preferences.CloseAfterLaunch;
        BackgroundAnimationSwitch.IsOn = AppInstance.Context.Preferences.BackgroundAnimationEnabled;
        AppInstance.Context.PreferencesStateChanged -= PreferencesStateChanged;
        AppInstance.Context.PreferencesStateChanged += PreferencesStateChanged;
        AppInstance.Context.PreferenceTransitions.BusyChanged -= PreferenceTransitions_BusyChanged;
        AppInstance.Context.PreferenceTransitions.BusyChanged += PreferenceTransitions_BusyChanged;
        BannerStyleBox.ItemsSource = HomeBanner.Styles;
        BannerStyleBox.SelectedValue = AppInstance.Context.Preferences.HomeBannerStyle;
        if (BannerStyleBox.SelectedItem is null)
        {
            BannerStyleBox.SelectedIndex = 0;
        }
        UpdateBannerPreview();
        UpdateThemeButton();
        AppInstance.Context.Updates.StateChanged -= Updates_StateChanged;
        AppInstance.Context.Updates.StateChanged += Updates_StateChanged;
        AppInstance.Context.GameUpdates.StateChanged -= GameUpdates_StateChanged;
        AppInstance.Context.GameUpdates.StateChanged += GameUpdates_StateChanged;
        AppInstance.Context.AssetUpdates.StateChanged -= AssetUpdates_StateChanged;
        AppInstance.Context.AssetUpdates.StateChanged += AssetUpdates_StateChanged;
        RefreshUpdateAvailability();
        _isLoading = false;
        UpdatePreferencesProtection();
    }

    internal void RefreshUpdateAvailability()
    {
        bool ended = UpdateDeadline.Default.HasEnded;
        UpdateSection.Visibility = ended ? Visibility.Collapsed : Visibility.Visible;
        if (ended) return;
        UpdateUpdateControls();
        UpdateGameUpdateControls();
        UpdateAssetUpdateControls();
    }

    private void LauncherSettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        AppInstance.Context.PreferenceTransitions.BusyChanged -= PreferenceTransitions_BusyChanged;
        AppInstance.Context.PreferencesStateChanged -= PreferencesStateChanged;
        AppInstance.Context.RevertPreferenceEdits();
        App.MainWindow.ApplyTheme(AppInstance.Context.Preferences.Theme);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) _motionSettings.AnimationsEnabledChanged -= MotionSettings_Changed;
        AppInstance.Context.Updates.StateChanged -= Updates_StateChanged;
        AppInstance.Context.GameUpdates.StateChanged -= GameUpdates_StateChanged;
        AppInstance.Context.AssetUpdates.StateChanged -= AssetUpdates_StateChanged;
    }

    private async void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || PreferencesBusy || !AppInstance.Context.CanSavePreferences) return;
        AppInstance.Context.Preferences.Theme = AppInstance.Context.Preferences.Theme == "Light" ? "Dark" : "Light";
        ApplyPreferenceControls();
        await SavePreferenceEditsAsync();
    }

    private async void CloseAfterLaunchSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || PreferencesBusy || !AppInstance.Context.CanSavePreferences) return;
        AppInstance.Context.Preferences.CloseAfterLaunch = CloseAfterLaunchSwitch.IsOn;
        await SavePreferenceEditsAsync();
    }

    private async void BannerStyleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || PreferencesBusy || !AppInstance.Context.CanSavePreferences || BannerStyleBox.SelectedValue is not string selected) return;
        AppInstance.Context.Preferences.HomeBannerStyle = selected;
        UpdateBannerPreview();
        await SavePreferenceEditsAsync();
    }

    // Transition ownership changes only on the UI thread; refresh before returning to input.
    private void PreferenceTransitions_BusyChanged(object? sender, EventArgs e) => UpdatePreferencesProtection();

    private void PreferencesStateChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(UpdatePreferencesProtection);

    private void UpdateBannerPreview()
    {
        string name = HomeBanner.Resolve(BannerStyleBox.SelectedValue as string).AssetName;
        ((ImageBrush)BannerPreview.Background).ImageSource =
            new BitmapImage(new Uri($"ms-appx:///Assets/{name}A.jpg"));
    }

    private void UpdateThemeButton()
    {
        bool isLight = string.Equals(
            AppInstance.Context.Preferences.Theme,
            "Light",
            StringComparison.OrdinalIgnoreCase);
        ThemeIcon.Glyph = isLight ? "\uE708" : "\uE706";
        ThemeButtonLabel.Text = isLight ? "ダークモードに切り替え" : "ライトモードに切り替え";
        AutomationProperties.SetName(ThemeToggleButton, ThemeButtonLabel.Text);
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await AppInstance.Context.Updates.CheckAsync();
    }

    private async void InstallUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (PreferencesBusy) return;
        try
        {
            await AppInstance.Context.PreferenceTransitions.RunUpdateAsync(async () =>
            {
                UpdatePreferencesProtection();
                ContentDialog confirmation = new()
                {
                    Title = "ランチャーをアップデートしますか？",
                    Content = "更新を検証して適用した後、TaikoDive Launcherを自動的に再起動します。" +
                        (HasUnsavedChanges ? "\n未保存のランチャー設定の変更を破棄します。" : ""),
                    PrimaryButtonText = HasUnsavedChanges ? "変更を破棄してアップデート" : "アップデート",
                    CloseButtonText = "キャンセル",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot,
                };
                return await confirmation.ShowAsync() == ContentDialogResult.Primary;
            }, () =>
            {
                AppInstance.Context.RevertPreferenceEdits();
                ApplyPreferenceControls();
            }, async () =>
            {
                OperationResult result = await AppInstance.Context.Updates.DownloadAndStartInstallerAsync();
                if (!result.Succeeded)
                    ShowStatus(InfoBarSeverity.Error, $"アップデートできませんでした: {result.Message}");
                return result.Succeeded;
            }, App.MainWindow.PrepareCloseAsync, () => AppInstance.Exit());
        }
        catch (Exception ex) { ShowStatus(InfoBarSeverity.Error, $"アップデートできませんでした: {ex.Message}"); }
        finally { UpdatePreferencesProtection(); }
    }

    private void Updates_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdateUpdateControls);
    }

    private void UpdateUpdateControls()
    {
        LauncherUpdateService updates = AppInstance.Context.Updates;
        CurrentVersionText.Text = $"現在のバージョン: {updates.CurrentVersionText}";
        UpdateStatusText.Text = updates.StatusMessage;
        UpdateDescriptionText.Text = FormatUpdateNotes(
            updates.LatestUpdate?.ReleaseNotes,
            updates.LatestUpdate is not null);
        bool isBusy = updates.State is
            LauncherUpdateState.Checking or
            LauncherUpdateState.Downloading or
            LauncherUpdateState.StartingInstaller;
        UpdateProgressRing.IsActive = isBusy;
        UpdateProgressRing.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressControls(
            UpdateProgressPanel,
            UpdateProgressBar,
            UpdateProgressText,
            isBusy,
            updates.ProgressPercentage,
            "ランチャー");
        UpdateStatusIcon.Visibility = isBusy ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusIcon.Symbol = GetStatusSymbol(updates.State);
        UpdateAvailableBadge.Visibility = updates.State == LauncherUpdateState.Available
            ? Visibility.Visible
            : Visibility.Collapsed;
        CheckUpdateButton.IsEnabled = !isBusy;
        InstallUpdateButton.IsEnabled = updates.State == LauncherUpdateState.Available;
        AutomationProperties.SetName(
            InstallUpdateButton,
            updates.State == LauncherUpdateState.Available
                ? "ランチャーのアップデートを適用"
                : "ランチャーのアップデートはありません");
    }

    private async void CheckGameUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await AppInstance.Context.GameUpdates.CheckAsync();
    }

    private async void InstallGameUpdateButton_Click(object sender, RoutedEventArgs e)
        => await InstallManagedAsync(AppInstance.Context.GameUpdates);

    private void GameUpdates_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdateGameUpdateControls);
    }

    private void UpdateGameUpdateControls()
    {
        GameUpdateService updates = AppInstance.Context.GameUpdates;
        bool hasInstallation = AppInstance.Context.Installation is not null;
        CurrentGameVersionText.Text = $"現在のバージョン: v{updates.CurrentVersionText}";
        GameUpdateStatusText.Text = hasInstallation ? updates.StatusMessage : string.Empty;
        GameUpdateDescriptionText.Text = FormatUpdateNotes(
            updates.LatestUpdate?.ReleaseNotes,
            updates.LatestUpdate is not null);
        bool isBusy = updates.State is
            GameUpdateState.Checking or
            GameUpdateState.Downloading or
            GameUpdateState.Verifying or
            GameUpdateState.Applying;
        GameUpdateProgressRing.IsActive = isBusy;
        GameUpdateProgressRing.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressControls(
            GameUpdateProgressPanel,
            GameUpdateProgressBar,
            GameUpdateProgressText,
            isBusy,
            updates.ProgressPercentage,
            "TaikoDive");
        GameUpdateStatusIcon.Visibility = isBusy || !hasInstallation ? Visibility.Collapsed : Visibility.Visible;
        GameUpdateStatusIcon.Symbol = GetStatusSymbol(updates.State);
        GameUpdateAvailableBadge.Visibility = updates.State == GameUpdateState.Available
            ? Visibility.Visible
            : Visibility.Collapsed;
        CheckGameUpdateButton.IsEnabled = hasInstallation && !isBusy;
        InstallGameUpdateButton.IsEnabled = hasInstallation && updates.State == GameUpdateState.Available;
        AutomationProperties.SetName(
            InstallGameUpdateButton,
            updates.State == GameUpdateState.Available
                ? "TaikoDiveのアップデートを適用"
                : "TaikoDiveのアップデートはありません");
    }

    private async void CheckAssetUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await AppInstance.Context.AssetUpdates.CheckAsync();
    }

    private async void InstallAssetUpdateButton_Click(object sender, RoutedEventArgs e)
        => await InstallManagedAsync(AppInstance.Context.AssetUpdates);

    private void AssetUpdates_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdateAssetUpdateControls);
    }

    private void UpdateAssetUpdateControls()
    {
        GameUpdateService updates = AppInstance.Context.AssetUpdates;
        bool hasInstallation = AppInstance.Context.Installation is not null;
        CurrentAssetVersionText.Text = $"現在のバージョン: v{updates.CurrentVersionText}";
        AssetUpdateStatusText.Text = hasInstallation ? updates.StatusMessage : string.Empty;
        AssetUpdateDescriptionText.Text = FormatUpdateNotes(
            updates.LatestUpdate?.ReleaseNotes,
            updates.LatestUpdate is not null);
        bool isBusy = updates.State is
            GameUpdateState.Checking or
            GameUpdateState.Downloading or
            GameUpdateState.Verifying or
            GameUpdateState.Applying;
        AssetUpdateProgressRing.IsActive = isBusy;
        AssetUpdateProgressRing.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressControls(
            AssetUpdateProgressPanel,
            AssetUpdateProgressBar,
            AssetUpdateProgressText,
            isBusy,
            updates.ProgressPercentage,
            "TaikoDive Asset");
        AssetUpdateStatusIcon.Visibility = isBusy || !hasInstallation ? Visibility.Collapsed : Visibility.Visible;
        AssetUpdateStatusIcon.Symbol = GetStatusSymbol(updates.State);
        AssetUpdateAvailableBadge.Visibility = updates.State == GameUpdateState.Available
            ? Visibility.Visible
            : Visibility.Collapsed;
        CheckAssetUpdateButton.IsEnabled = hasInstallation && !isBusy;
        InstallAssetUpdateButton.IsEnabled = hasInstallation && updates.State == GameUpdateState.Available;
        AutomationProperties.SetName(
            InstallAssetUpdateButton,
            updates.State == GameUpdateState.Available
                ? "TaikoDive Assetのアップデートを適用"
                : "TaikoDive Assetのアップデートはありません");
    }

    private static string FormatUpdateNotes(string? releaseNotes, bool manifestLoaded)
    {
        if (!string.IsNullOrWhiteSpace(releaseNotes))
        {
            return releaseNotes.Trim();
        }

        return manifestLoaded
            ? "このアップデートには更新内容が登録されていません。"
            : "アップデート内容は更新確認後に表示されます。";
    }

    private static void UpdateProgressControls(
        Grid panel,
        ProgressBar progressBar,
        TextBlock progressText,
        bool isBusy,
        double? percentage,
        string updateName)
    {
        panel.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        bool isDeterminate = percentage.HasValue;
        progressBar.IsIndeterminate = isBusy && !isDeterminate;
        progressBar.Value = percentage ?? 0;
        progressText.Text = isDeterminate ? $"{percentage!.Value:0}%" : "処理中";
        AutomationProperties.SetName(
            progressBar,
            isDeterminate
                ? $"{updateName}のアップデート進捗 {percentage!.Value:0}%"
                : $"{updateName}のアップデートを処理中");
    }

    private static Symbol GetStatusSymbol(LauncherUpdateState state) => state switch
    {
        LauncherUpdateState.Available => Symbol.Download,
        LauncherUpdateState.UpToDate => Symbol.Accept,
        LauncherUpdateState.Failed => Symbol.Important,
        _ => Symbol.Help,
    };

    private static Symbol GetStatusSymbol(GameUpdateState state) => state switch
    {
        GameUpdateState.Available => Symbol.Download,
        GameUpdateState.UpToDate or GameUpdateState.Completed => Symbol.Accept,
        GameUpdateState.Failed => Symbol.Important,
        _ => Symbol.Help,
    };

    private void ShowStatus(InfoBarSeverity severity, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
