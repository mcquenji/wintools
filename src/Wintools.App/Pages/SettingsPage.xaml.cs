using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Wintools.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly bool _isReady;

    public SettingsPage()
    {
        InitializeComponent();
        ThemeBox.SelectedIndex = (int)App.Settings.Theme;
        _isReady = true;
        Tool.ShowContent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.Updater.Changed += ShowUpdate;
        ShowUpdate();
        DevOptions.Ready(nameof(SettingsPage));
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.Updater.Changed -= ShowUpdate;
    }

    private void ShowUpdate()
    {
        UpdateCard.Description = Format.Join("  ·  ", $"Version {Updater.Version}", App.Updater.Status);
        UpdateButton.Content = App.Updater.IsReady ? "Restart now" : "Check for updates";
        UpdateButton.IsEnabled = App.Updater.IsReady || App.Updater.CanCheck;
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady)
            return;
        App.Settings.Theme = (ElementTheme)ThemeBox.SelectedIndex;
        App.Settings.Save();
        App.Window.ApplyTheme();
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (App.Updater.IsReady)
            App.Updater.Restart();
        else
            _ = App.Updater.CheckAsync(force: true);
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(App.DataFolder);
        Process.Start(new ProcessStartInfo(App.DataFolder) { UseShellExecute = true })?.Dispose();
    }
}
