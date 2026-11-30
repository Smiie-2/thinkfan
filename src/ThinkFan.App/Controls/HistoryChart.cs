using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ThinkFan.App.ViewModels;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ThinkFan.App.Controls;

/// <summary>
/// Rolling 5-minute history chart drawn with WinUI shapes only — no Win2D, no chart package.
/// Plots CPU temperature (°C, left axis) as a filled area with a stroke, and fan level
/// (0-7, right axis) as a lighter step line.
/// </summary>
public sealed partial class HistoryChart : UserControl
{
    private const double PadLeft = 40;
    private const double PadRight = 40;
    private const double PadTop = 12;
    private const double PadBottom = 22;

    private const double TempMin = 20;
    private const double TempMax = 110;

    private ObservableCollection<HistorySample>? _items;

    public HistoryChart()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
    }

    /// <summary>Bind the sample collection. Safe to call repeatedly.</summary>
    public void Attach(ObservableCollection<HistorySample> items)
    {
        if (_items is not null)
        {
            _items.CollectionChanged -= OnItemsChanged;
        }

        _items = items;
        _items.CollectionChanged += OnItemsChanged;
        Redraw();
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            Redraw();
        }
        else
        {
            DispatcherQueue.TryEnqueue(Redraw);
        }
    }

    public void Redraw()
    {
        var host = PlotHost;
        var w = host.ActualWidth;
        var h = host.ActualHeight;
        if (w < 40 || h < 40)
        {
            return;
        }

        host.Children.Clear();

        var plotW = w - PadLeft - PadRight;
        var plotH = h - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0)
        {
            return;
        }

        var gridBrush = Brush("TfGridBrush");
        var tempBrush = Brush("TfHotBrush");
        var levelBrush = Brush("TfAccentBrush");
        var textBrush = Brush("TfTextTertiaryBrush");

        // ---- horizontal grid + left axis labels (temperature) ----
        for (var t = 30; t <= 110; t += 20)
        {
            var y = YForTemp(t, plotH);
            host.Children.Add(new Line
            {
                X1 = PadLeft, X2 = PadLeft + plotW, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = [3, 4],
            });

            host.Children.Add(Text(t.ToString(), 10, textBrush, 0, y - 7, PadLeft - 8, 14,
                TextAlignment.Right));
        }

        // ---- right axis labels (fan level: 0, 4, 7, Disengaged) ----
        foreach (var (lvl, label) in new (int Lvl, string Label)[] { (0, "0"), (4, "4"), (7, "7"), (Models.FanLevels.Disengaged, "D") })
        {
            var y = YForLevel(lvl, plotH);
            host.Children.Add(Text(label, 10, textBrush, PadLeft + plotW + 6, y - 7, 28, 14,
                TextAlignment.Left));
        }

        if (_items is null || _items.Count < 2)
        {
            host.Children.Add(Text("Collecting…", 12, textBrush, PadLeft + 8, PadTop + 8, 200, 18,
                TextAlignment.Left));
            return;
        }

        var samples = _items.ToList();

        // ---- fan level step line (drawn first so the temp area sits on top) ----
        var levelPath = BuildStepLine(samples, plotW, plotH);
        host.Children.Add(new Path
        {
            Data = levelPath,
            Stroke = levelBrush,
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
            Opacity = 0.75,
        });

        // ---- temperature filled area + stroke ----
        var areaPath = BuildTempArea(samples, plotW, plotH);
        host.Children.Add(new Path
        {
            Data = areaPath,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x40, 0xFF, 0x6B, 0x5C), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0x6B, 0x5C), Offset = 1 },
                },
            },
        });

        host.Children.Add(new Path
        {
            Data = BuildTempLine(samples, plotW, plotH),
            Stroke = tempBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
        });

        // ---- current value marker ----
        var last = samples[^1];
        var lx = XForAge(last.AgeSeconds, plotW);
        var ly = YForTemp(last.CpuTempC, plotH);

        host.Children.Add(new Ellipse
        {
            Width = 9, Height = 9,
            Fill = tempBrush,
            Stroke = Brush("TfCardBackgroundStrongBrush"),
            StrokeThickness = 2,
            Margin = new Thickness(lx - 4.5, ly - 4.5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        });

        // ---- x axis labels ----
        var labels = new (double Age, string Text)[]
        {
            (300, "5 min"),
            (240, "4 min"),
            (180, "3 min"),
            (120, "2 min"),
            (60, "1 min"),
            (0, "now"),
        };

        foreach (var (age, label) in labels)
        {
            var x = XForAge(age, plotW);
            var alignment = age switch
            {
                300 => TextAlignment.Left,
                0 => TextAlignment.Right,
                _ => TextAlignment.Center,
            };
            var width = age switch
            {
                300 or 0 => 46.0,
                _ => 40.0,
            };
            var offset = age switch
            {
                300 => 0,
                0 => -46,
                _ => -20,
            };

            host.Children.Add(Text(label, 10, textBrush, x + offset, PadTop + plotH + 5,
                width, 14, alignment));
        }
    }

    private static PathGeometry BuildStepLine(List<HistorySample> samples, double plotW, double plotH)
    {
        var geo = new PathGeometry();
        var fig = new PathFigure
        {
            StartPoint = new Point(XForAge(samples[0].AgeSeconds, plotW), YForLevel(samples[0].FanLevel, plotH)),
            IsClosed = false,
            IsFilled = false,
        };

        for (var i = 1; i < samples.Count; i++)
        {
            var x = XForAge(samples[i].AgeSeconds, plotW);
            var y = YForLevel(samples[i].FanLevel, plotH);
            var prevY = YForLevel(samples[i - 1].FanLevel, plotH);

            fig.Segments.Add(new LineSegment { Point = new Point(x, prevY) });
            fig.Segments.Add(new LineSegment { Point = new Point(x, y) });
        }

        geo.Figures.Add(fig);
        return geo;
    }

    private static PathGeometry BuildTempLine(List<HistorySample> samples, double plotW, double plotH)
    {
        var geo = new PathGeometry();
        var fig = new PathFigure
        {
            StartPoint = new Point(XForAge(samples[0].AgeSeconds, plotW), YForTemp(samples[0].CpuTempC, plotH)),
            IsClosed = false,
            IsFilled = false,
        };

        for (var i = 1; i < samples.Count; i++)
        {
            fig.Segments.Add(new LineSegment
            {
                Point = new Point(XForAge(samples[i].AgeSeconds, plotW), YForTemp(samples[i].CpuTempC, plotH)),
            });
        }

        geo.Figures.Add(fig);
        return geo;
    }

    private static PathGeometry BuildTempArea(List<HistorySample> samples, double plotW, double plotH)
    {
        var geo = new PathGeometry();
        var bottom = PadTop + plotH;
        var fig = new PathFigure
        {
            StartPoint = new Point(XForAge(samples[0].AgeSeconds, plotW), bottom),
            IsClosed = true,
            IsFilled = true,
        };

        fig.Segments.Add(new LineSegment
        {
            Point = new Point(XForAge(samples[0].AgeSeconds, plotW), YForTemp(samples[0].CpuTempC, plotH)),
        });

        for (var i = 1; i < samples.Count; i++)
        {
            fig.Segments.Add(new LineSegment
            {
                Point = new Point(XForAge(samples[i].AgeSeconds, plotW), YForTemp(samples[i].CpuTempC, plotH)),
            });
        }

        var lastX = XForAge(samples[^1].AgeSeconds, plotW);
        fig.Segments.Add(new LineSegment { Point = new Point(lastX, bottom) });

        geo.Figures.Add(fig);
        return geo;
    }

    /// <summary>Map "seconds ago" (0-300) to an x offset inside the plot area.</summary>
    private static double XForAge(double ageSeconds, double plotW)
    {
        var clamped = Math.Clamp(ageSeconds, 0, DashboardViewModel.HistorySeconds);
        var fraction = (DashboardViewModel.HistorySeconds - clamped) / DashboardViewModel.HistorySeconds;
        return PadLeft + (fraction * plotW);
    }

    private static double YForTemp(double tempC, double plotH)
    {
        var clamped = Math.Clamp(tempC, TempMin, TempMax);
        var fraction = (clamped - TempMin) / (TempMax - TempMin);
        return PadTop + plotH - (fraction * plotH);
    }

    private static double YForLevel(int level, double plotH)
    {
        var slot = Models.FanLevels.SlotIndex(level);
        var fraction = slot / 8.0;

        // Sit the level line in the lower 45% of the plot so it doesn't fight the temp curve.
        var usable = plotH * 0.45;
        return PadTop + plotH - (fraction * usable);
    }

    private static TextBlock Text(string text, double size, Brush brush, double x, double y,
        double width, double height, TextAlignment align)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = brush,
            TextAlignment = align,
            Width = width,
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(x, y, 0, 0),
        };

        return tb;
    }

    private static Brush Brush(string key) =>
        (Brush)Application.Current.Resources[key];
}
