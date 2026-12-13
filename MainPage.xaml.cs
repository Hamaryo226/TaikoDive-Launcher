using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using TaikoDiveLauncher.Models;
using TaikoDiveLauncher.Pages;
using TaikoDiveLauncher.Services;

namespace TaikoDiveLauncher;

public sealed partial class MainPage : Page
{
    private static readonly string[] NavigationOrder =
        ["home", "profiles", "songs", "play-activity", "input-settings", "settings", "launcher-settings"];

    private readonly DispatcherTimer _deadlineTimer = new();
    private NavigationViewItem? _currentNavigationItem;
    private bool _suppressSelectionChanged;
    private string _currentTag = "home";

    public static MainPage? Current { get; private set; }
    public bool PreferencesOperationBusy => ContentFrame.Content is LauncherSettingsPage { PreferencesBusy: true };

    public MainPage()
    {
        InitializeComponent();
        UpdateNotice.IsOpen = !UpdateDeadline.Default.HasEnded;
        _deadlineTimer.Tick += (_, _) => RefreshUpdateDeadline();
        Loaded += MainPage_Loaded;
        Unloaded += MainPage_Unloaded;
    }

    private void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        Current = this;
        ((App)Application.Current).Context.PreferencesStateChanged += PreferencesStateChanged;
        UpdatePreferencesProtection();
        ((App)Application.Current).Context.Updates.StateChanged -= Updates_StateChanged;
        ((App)Application.Current).Context.Updates.StateChanged += Updates_StateChanged;
        _suppressSelectionChanged = true;
        ShellNavigation.SelectedItem = HomeItem;
        _suppressSelectionChanged = false;
        _currentNavigationItem = HomeItem;
        Navigate("home");
        InstallationBanner.IsOpen = ((App)Application.Current).Context.Installation is null;
        RefreshLauncherBadge();
        RefreshUpdateDeadline();
    }

    private void RefreshUpdateDeadline()
    {
        _deadlineTimer.Stop();
        TimeSpan remaining = UpdateDeadline.Default.Remaining;
        if (remaining > TimeSpan.Zero)
        {
            _deadlineTimer.Interval = remaining > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : remaining;
            _deadlineTimer.Start();
            return;
        }

        UpdateNotice.IsOpen = false;
        RefreshLauncherBadge();
        if (ContentFrame.Content is LauncherSettingsPage settings) settings.RefreshUpdateAvailability();
    }

    private void MainPage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        AlertsPanel.Margin = e.NewSize.Width < 820
            ? new Thickness(12, 56, 12, 0)
            : new Thickness(12, 8, 12, 0);
    }

    private void MainPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).Context.PreferencesStateChanged -= PreferencesStateChanged;
        ((App)Application.Current).Context.Updates.StateChanged -= Updates_StateChanged;
        _deadlineTimer.Stop();
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
    }

    private void PreferencesStateChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(UpdatePreferencesProtection);

    private void UpdatePreferencesProtection()
    {
        var context = ((App)Application.Current).Context;
        PreferencesProtectionBanner.IsOpen = !context.CanSavePreferences;
        PreferencesProtectionBanner.Message = context.PreferencesProtectionReason + " 表示は一時的な値です。";
    }

    public void NavigateTo(string tag)
    {
        NavigationViewItem? target = ShellNavigation.MenuItems
            .Concat(ShellNavigation.FooterMenuItems)
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag as string == tag);
        if (target is not null)
        {
            ShellNavigation.SelectedItem = target;
        }
    }

    private async void ShellNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressSelectionChanged || args.SelectedItemContainer is not NavigationViewItem target)
        {
            return;
        }

        await RequestNavigationAsync(target);
    }

    private async Task RequestNavigationAsync(NavigationViewItem target)
    {
        if (ReferenceEquals(target, _currentNavigationItem) || target.Tag is not string tag)
        {
            return;
        }

        var transitions = ((App)Application.Current).Context.PreferenceTransitions;
        if (transitions.IsBusy || ContentFrame.Content is LauncherSettingsPage { PreferencesBusy: true })
        {
            RestoreCurrentSelection();
            return;
        }
        bool moved = await transitions.RunAsync(async () =>
        {
        if (ContentFrame.Content is IUnsavedChangesAware { HasUnsavedChanges: true } page)
        {
            ContentDialog dialog = new()
            {
                Title = "変更を保存していません",
                Content = $"{page.UnsavedChangesName}の変更は保存されていません。破棄して別のページへ移動しますか？",
                PrimaryButtonText = "破棄して移動",
                CloseButtonText = "このページに戻る",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
            };

            ContentDialogResult result;
            try
            {
                ShellNavigation.IsEnabled = false;
                result = await dialog.ShowAsync();
            }
            finally
            {
                ShellNavigation.IsEnabled = true;
            }

            if (result != ContentDialogResult.Primary)
            {
                return false;
            }
        }
        return true;
        }, () =>
        {
            Navigate(tag);
            _currentNavigationItem = target;
            return Task.CompletedTask;
        });
        if (!moved) RestoreCurrentSelection();
    }

    private void RestoreCurrentSelection()
    {
        _suppressSelectionChanged = true;
        ShellNavigation.SelectedItem = _currentNavigationItem;
        _suppressSelectionChanged = false;
    }

    private void Navigate(string tag)
    {
        Type pageType = tag switch
        {
            "profiles" => typeof(ProfilesPage),
            "songs" => typeof(SongsPage),
            "play-activity" => typeof(PlayActivityPage),
            "input-settings" => typeof(InputSettingsPage),
            "settings" => typeof(LaunchSettingsPage),
            "launcher-settings" => typeof(LauncherSettingsPage),
            _ => typeof(HomePage),
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            SlideNavigationTransitionEffect effect =
                Array.IndexOf(NavigationOrder, tag) >= Array.IndexOf(NavigationOrder, _currentTag)
                    ? SlideNavigationTransitionEffect.FromRight
                    : SlideNavigationTransitionEffect.FromLeft;
            ContentFrame.Navigate(pageType, null, new SlideNavigationTransitionInfo { Effect = effect });
        }

        _currentTag = tag;
    }

    private void Updates_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(RefreshLauncherBadge);
    }

    private void RefreshLauncherBadge()
    {
        bool available = ((App)Application.Current).Context.Updates.AvailableUpdate is not null;
        LauncherUpdateBadge.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(LauncherSettingsItem, available ? "ランチャーの更新あり" : string.Empty);
    }

    private void OpenUpdateSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ShellNavigation.SelectedItem = LauncherSettingsItem;
    }
}
