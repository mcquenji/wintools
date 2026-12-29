using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Wintools.Core;

namespace Wintools;

/// <summary>Not a mistake, but something to agree to before the same button carries on.</summary>
public sealed class QuestionException(string message) : WintoolsException(message);

/// <summary>
/// Menus and dialogs. WinUI puts menus in windows of their own with a desktop acrylic backdrop, which are larger than
/// the menu and show as a halo around it. Drawn inside the app window, a menu is just its rounded border.
/// </summary>
public static class Popups
{
    /// <param name="Glyph">From Segoe Fluent Icons.</param>
    public sealed record Command(string Glyph, string Text, Action Run)
    {
        public bool IsEnabled { get; init; } = true;
    }

    /// <summary>Opens a menu below a button. A null leaves a line between groups.</summary>
    public static void ShowMenu(FrameworkElement owner, params Command?[] commands)
    {
        var menu = new MenuFlyout
        {
            ShouldConstrainToRootBounds = true,
            SystemBackdrop = null,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["PopupMenuStyle"],
        };
        foreach (var command in commands)
        {
            if (command is null)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                continue;
            }
            var item = new MenuFlyoutItem { Text = command.Text, Icon = new FontIcon { Glyph = command.Glyph }, IsEnabled = command.IsEnabled };
            item.Click += (_, _) => command.Run();
            menu.Items.Add(item);
        }
        menu.ShowAt(owner);
    }

    /// <summary>Keeps the list of suggestions inside the window too.</summary>
    public static void KeepSuggestionsInWindow(AutoSuggestBox box)
    {
        void Apply()
        {
            if (FindChild<Popup>(box) is { } popup)
                popup.ShouldConstrainToRootBounds = true;
        }
        if (box.IsLoaded)
            Apply();
        box.Loaded += (_, _) => Apply();
    }

    public static ContentDialog CreateDialog(string title, object content, string primary, string close = "Cancel") => Prepare(new ContentDialog
    {
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = close,
        DefaultButton = ContentDialogButton.Primary,
    });

    /// <summary>A dialog is not part of the page, so it needs to be told where it belongs and which theme it has.</summary>
    public static ContentDialog Prepare(ContentDialog dialog)
    {
        dialog.XamlRoot = App.Window.Content.XamlRoot;
        dialog.Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        dialog.RequestedTheme = App.Window.Theme;
        return dialog;
    }

    public static async Task<bool> ConfirmAsync(string title, string text, string action) =>
        await CreateDialog(title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, action).ShowAsync() == ContentDialogResult.Primary;

    /// <summary>Shows a form and keeps it open, with the reason, until saving works or the user gives up.</summary>
    public static async Task<bool> ShowFormAsync(string title, Panel form, string action, Func<Task> save)
    {
        var problem = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = true, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        form.Children.Add(problem);
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(progress, "Working");
        progress.SizeChanged += (_, _) => progress.StartBringIntoView();
        form.Children.Add(progress);
        var dialog = CreateDialog(title, new ScrollViewer { Content = form, Padding = new Thickness(0, 0, 16, 0), Margin = new Thickness(0, 0, -16, 0) }, action);
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;

        var width = form.Width;
        var root = dialog.XamlRoot;
        void Fit() => form.Width = Math.Min(width, root.Size.Width - 56); // Without the space around the content of a dialog.
        void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs e) => Fit();
        Fit();
        root.Changed += Root_Changed;
        dialog.Closed += (_, _) => root.Changed -= Root_Changed;
        problem.SizeChanged += (_, _) => problem.StartBringIntoView();

        var isSaving = false;
        dialog.Closing += (_, e) => e.Cancel |= isSaving;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            // Turning the button off instead would move the focus to Cancel, which then looks like the main button.
            if (isSaving)
            {
                e.Cancel = true;
                return;
            }
            isSaving = true;
            var wait = e.GetDeferral();
            problem.Visibility = Visibility.Collapsed;
            try
            {
                var saving = save();
                // Most changes are done before anyone could read a progress bar.
                if (await Task.WhenAny(saving, Task.Delay(300)) != saving)
                    progress.Visibility = Visibility.Visible;
                await saving;
            }
            catch (Exception error)
            {
                e.Cancel = true;
                problem.Severity = error is QuestionException ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
                problem.Message = Errors.Describe(error);
                problem.Visibility = Visibility.Visible;
            }
            progress.Visibility = Visibility.Collapsed;
            isSaving = false;
            wait.Complete();
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match || (match = FindChild<T>(child)!) is not null)
                return match;
        }
        return null;
    }
}
