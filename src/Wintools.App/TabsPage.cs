using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace Wintools;

/// <summary>Opens a page at one of its tabs.</summary>
public sealed record TabRequest(string Tab, string? Filter);

public sealed record Tab(string Id, string Text, Type Page);

/// <summary>A page that is divided into tabs, each of which is a page of its own.</summary>
public abstract partial class TabsPage : Page
{
    // The tab that was open last, for the next time the page opens.
    private static readonly Dictionary<Type, string> LastTabs = [];

    private readonly SelectorBar _bar = new() { Margin = new Thickness(-12, 4, 0, 0) };
    private readonly Frame _frame = new();
    private Tab[] _tabs = [];
    private string? _filter;

    protected void Build(string title, string description, params Tab[] tabs)
    {
        _tabs = tabs;
        foreach (var tab in tabs)
            _bar.Items.Add(new SelectorBarItem { Text = tab.Text, Tag = tab });

        var heading = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        var header = new StackPanel
        {
            MaxWidth = 1000,
            Spacing = 4,
            Children = { heading, new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 }, _bar },
        };
        var grid = new Grid { RowDefinitions = { new() { Height = GridLength.Auto }, new() } };
        Grid.SetRow(_frame, 1);
        grid.Children.Add(header);
        grid.Children.Add(_frame);
        Content = grid;

        SizeChanged += (_, e) => header.Margin = e.NewSize.Width < 640 ? new Thickness(16, 16, 16, 0) : new Thickness(36, 16, 36, 0);
        _bar.SelectionChanged += (_, _) => Open((Tab)_bar.SelectedItem.Tag);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var request = e.Parameter as TabRequest;
        var wanted = request?.Tab ?? LastTabs.GetValueOrDefault(GetType());
        _filter = request?.Filter;
        var index = Math.Max(0, Array.FindIndex(_tabs, t => t.Id == wanted));
        _bar.SelectedItem = _bar.Items[index];
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        // Lets the open tab stop its timers.
        _frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo());
    }

    private void Open(Tab tab)
    {
        LastTabs[GetType()] = tab.Id;
        _frame.Navigate(tab.Page, _filter, new SuppressNavigationTransitionInfo());
        _frame.BackStack.Clear();
        _filter = null;
    }
}
