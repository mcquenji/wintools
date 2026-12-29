using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Wintools.Core;

namespace Wintools.Controls;

/// <summary>
/// The frame every page shares: title, buttons, a row for filters, and a scrolling column that shows its content, a
/// progress ring, or a message when there is nothing to show or something went wrong.
/// </summary>
[ContentProperty(Name = nameof(Body))]
public sealed partial class ToolView : Control
{
    private const double ColumnWidth = 1000;
    private const double WideMargin = 36;
    private const double NarrowMargin = 16;

    public static readonly DependencyProperty TitleProperty = Register<string>(nameof(Title), "");
    public static readonly DependencyProperty DescriptionProperty = Register<string>(nameof(Description), "");
    public static readonly DependencyProperty ActionsProperty = Register<object?>(nameof(Actions), null);
    public static readonly DependencyProperty ToolbarProperty = Register<object?>(nameof(Toolbar), null);
    public static readonly DependencyProperty BodyProperty = Register<object?>(nameof(Body), null);

    private FrameworkElement? _header, _toolbar, _content, _message, _actions;
    private ScrollViewer? _scroller;
    private ProgressRing? _progress;
    private FontIcon? _icon;
    private TextBlock? _messageTitle, _messageText;
    private Button? _retry;
    private Action _show = () => { };

    public ToolView()
    {
        DefaultStyleKey = typeof(ToolView);
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    public event Action? Retry;

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public object? Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
    public object? Toolbar { get => GetValue(ToolbarProperty); set => SetValue(ToolbarProperty, value); }


    // Not a ContentControl: an empty presenter in its template would try to show the content a second time.
    public object? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }

    public void ShowContent() => Show(progress: false, content: true);

    public void ShowLoading() => Show(progress: true, content: false);

    public void ShowEmpty(string glyph, string title, string text) => Show(false, false, glyph, title, text);

    public void ShowError(Exception error) => Show(false, false, "", "This could not be loaded", Errors.Describe(error), canRetry: true);

    private void Show(bool progress, bool content, string? glyph = null, string title = "", string text = "", bool canRetry = false)
    {
        _show = () =>
        {
            _progress!.IsActive = progress;
            _scroller!.Visibility = Visible(content);
            _message!.Visibility = Visible(glyph is not null);
            _icon!.Glyph = glyph ?? "";
            _messageTitle!.Text = title;
            _messageText!.Text = text;
            _retry!.Visibility = Visible(canRetry);
        };
        if (_progress is not null)
            _show();
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _header = (FrameworkElement)GetTemplateChild("HeaderHost");
        _toolbar = (FrameworkElement)GetTemplateChild("ToolbarHost");
        _content = (FrameworkElement)GetTemplateChild("ContentHost");
        _actions = (FrameworkElement)GetTemplateChild("ActionsHost");
        _scroller = (ScrollViewer)GetTemplateChild("Scroller");
        _progress = (ProgressRing)GetTemplateChild("Progress");
        _message = (FrameworkElement)GetTemplateChild("MessageHost");
        _icon = (FontIcon)GetTemplateChild("MessageIcon");
        _messageTitle = (TextBlock)GetTemplateChild("MessageTitle");
        _messageText = (TextBlock)GetTemplateChild("MessageText");
        _retry = (Button)GetTemplateChild("RetryButton");
        _retry.Click += (_, _) => Retry?.Invoke();
        // Pages inside of tabs have no title of their own.
        _header.Visibility = Visible(Title.Length > 0);
        ((TextBlock)GetTemplateChild("DescriptionText")).Visibility = Visible(Description.Length > 0);
        _toolbar.Visibility = Visible(Toolbar is not null);
        _show();
        Arrange(ActualWidth);
    }

    private void Arrange(double width)
    {
        if (_header is null || width == 0)
            return;
        var isNarrow = width < 640;
        var margin = isNarrow ? NarrowMargin : WideMargin;
        _header.Margin = new Thickness(margin, 16, margin, 0);
        _toolbar!.Margin = new Thickness(margin, Title.Length > 0 ? 16 : 4, margin, 0);
        // Set from the outside: lists report a smaller width as soon as they are scrolled out of view.
        _content!.Width = Math.Min(ColumnWidth, width - 2 * margin);
        Grid.SetColumn(_actions, isNarrow ? 0 : 1);
        Grid.SetRow(_actions, isNarrow ? 1 : 0);
        _actions!.HorizontalAlignment = isNarrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static DependencyProperty Register<T>(string name, T value) =>
        DependencyProperty.Register(name, typeof(T), typeof(ToolView), new PropertyMetadata(value));
}

public enum BadgeTone { Neutral, Good, Warning }

/// <summary>A short remark next to the name of something. Without a text it is not there at all.</summary>
public sealed partial class Badge : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Badge),
        new PropertyMetadata("", (badge, _) => ((Badge)badge).Update()));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(BadgeTone), typeof(Badge),
        new PropertyMetadata(BadgeTone.Neutral, (badge, _) => ((Badge)badge).Update()));

    public Badge()
    {
        DefaultStyleKey = typeof(Badge);
        Visibility = Visibility.Collapsed;
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public BadgeTone Tone { get => (BadgeTone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    protected override void OnApplyTemplate() => Update();

    private void Update()
    {
        Visibility = string.IsNullOrEmpty(Text) ? Visibility.Collapsed : Visibility.Visible;
        VisualStateManager.GoToState(this, Tone.ToString(), false);
    }
}
