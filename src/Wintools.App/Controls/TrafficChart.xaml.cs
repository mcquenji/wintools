using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Wintools.Controls;

/// <summary>Two lines for the speed down and up, newest on the right, with the exact values under the pointer.</summary>
public sealed partial class TrafficChart : UserControl
{
    private const double Left = 76;
    private const double Top = 8;
    private const double Bottom = 24;

    private IReadOnlyList<TrafficSample> _samples = [];
    private double _max = 1;
    private double? _pointer;

    public TrafficChart() => InitializeComponent();

    public void Show(IReadOnlyList<TrafficSample> samples)
    {
        _samples = samples;
        Draw();
    }

    private double PlotWidth => Math.Max(1, ActualWidth - Left);

    private double PlotHeight => ActualHeight - Top - Bottom;

    private double X(int index) => Left + PlotWidth * (TrafficHistory.Length - _samples.Count + index) / (TrafficHistory.Length - 1);

    private double Y(double value) => Top + PlotHeight * (1 - value / _max);

    private void Chart_SizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    private void Draw()
    {
        if (ActualWidth == 0)
            return;
        _max = RoundUp(_samples.Select(s => Math.Max(s.Received, s.Sent)).DefaultIfEmpty(0).Max());

        Place(GridTop, LabelTop, _max);
        Place(GridMiddle, LabelMiddle, _max / 2);
        GridBottom.X1 = Left;
        GridBottom.X2 = ActualWidth;
        GridBottom.Y1 = GridBottom.Y2 = Y(0);
        Canvas.SetLeft(LabelStart, Left);
        Canvas.SetTop(LabelStart, ActualHeight - 18);
        LabelEnd.Measure(new Size(200, 50));
        Canvas.SetLeft(LabelEnd, ActualWidth - LabelEnd.DesiredSize.Width);
        Canvas.SetTop(LabelEnd, ActualHeight - 18);

        ReceivedLine.Points = Points(s => s.Received);
        SentLine.Points = Points(s => s.Sent);
        DrawPointer();
    }

    private void Place(Line line, TextBlock label, double value)
    {
        line.X1 = Left;
        line.X2 = ActualWidth;
        line.Y1 = line.Y2 = Y(value);
        label.Text = Format.Speed(value);
        Canvas.SetTop(label, Y(value) - 8);
    }

    private PointCollection Points(Func<TrafficSample, double> value)
    {
        var points = new PointCollection();
        for (var i = 0; i < _samples.Count; i++)
            points.Add(new Point(X(i), Y(value(_samples[i]))));
        return points;
    }

    /// <summary>The next value that is 1, 2 or 5 followed by zeros, in steps of 1024 like the labels.</summary>
    private static double RoundUp(double value)
    {
        var step = 10_240.0;
        foreach (var factor in Enumerable.Repeat<double[]>([2, 2.5, 2], 12).SelectMany(f => f))
        {
            if (step >= value)
                return step;
            step *= factor;
            // 1000 KB would be shown as 1 MB, so go on from there.
            if (Math.Abs(step / 1024 - 1000) < 1 || Math.Abs(step / 1024 / 1024 - 1000) < 1)
                step *= 1.024;
        }
        return value;
    }

    private void Plot_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _pointer = e.GetCurrentPoint(this).Position.X;
        DrawPointer();
    }

    private void Plot_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointer = null;
        DrawPointer();
    }

    private void DrawPointer()
    {
        var isVisible = _pointer is not null && _samples.Count > 0;
        foreach (var part in new UIElement[] { Crosshair, SentDot, ReceivedDot, Tip })
            part.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!isVisible)
            return;

        var index = Enumerable.Range(0, _samples.Count).MinBy(i => Math.Abs(X(i) - _pointer!.Value));
        var (x, sample) = (X(index), _samples[index]);
        Crosshair.X1 = Crosshair.X2 = x;
        Crosshair.Y1 = Top;
        Crosshair.Y2 = Y(0);
        Move(ReceivedDot, x, Y(sample.Received));
        Move(SentDot, x, Y(sample.Sent));
        TipTime.Text = sample.Time.ToString("T");
        TipReceived.Text = Format.Speed(sample.Received);
        TipSent.Text = Format.Speed(sample.Sent);
        Canvas.SetLeft(Tip, x + 12 + Tip.Width > ActualWidth ? x - 12 - Tip.Width : x + 12);
        Canvas.SetTop(Tip, Top + 8);

        static void Move(Ellipse dot, double x, double y)
        {
            Canvas.SetLeft(dot, x - 5);
            Canvas.SetTop(dot, y - 5);
        }
    }
}
