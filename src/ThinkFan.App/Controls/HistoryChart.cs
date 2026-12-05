using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Controls;

/// <summary>
/// Rolling 5-minute history chart rendered directly with Avalonia <see cref="DrawingContext"/>.
/// Plots CPU temperature (°C, left axis) as a filled area with a stroke, and fan level
/// (0–7 / Disengaged, right axis) as a lighter step line.
/// </summary>
public sealed class HistoryChart : Control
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
        ClipToBounds = true;
    }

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

    public void Redraw() => InvalidateVisual();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            InvalidateVisual();
        }
        else
        {
            Dispatcher.UIThread.Post(InvalidateVisual);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 40 || h < 40) return;

        var plotW = w - PadLeft - PadRight;
        var plotH = h - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0) return;

        var gridBrush = App.GetBrush("TfGridBrush");
        var tempBrush = App.GetBrush("TfHotBrush");
        var levelBrush = App.GetBrush("TfAccentBrush");
        var textBrush = App.GetBrush("TfTextTertiaryBrush");
        var bgStrongBrush = App.GetBrush("TfCardBackgroundStrongBrush");

        var gridPen = new Pen(gridBrush, 1, new DashStyle([3, 4], 0));
        var typeface = new Typeface(FontFamily.Default);

        // ---- horizontal grid + left axis labels (temperature) ----
        for (var t = 30; t <= 110; t += 20)
        {
            var y = YForTemp(t, plotH);
            context.DrawLine(gridPen, new Point(PadLeft, y), new Point(PadLeft + plotW, y));
            DrawText(context, t.ToString(CultureInfo.InvariantCulture), 10, textBrush, typeface,
                0, y - 7, PadLeft - 8, TextAlignment.Right);
        }

        // ---- right axis labels (fan level: 0, 4, 7, Disengaged) ----
        foreach (var (lvl, label) in new (int Lvl, string Label)[] { (0, "0"), (4, "4"), (7, "7"), (FanLevels.Disengaged, "D") })
        {
            var y = YForLevel(lvl, plotH);
            DrawText(context, label, 10, textBrush, typeface,
                PadLeft + plotW + 6, y - 7, 28, TextAlignment.Left);
        }

        if (_items is null || _items.Count < 2)
        {
            DrawText(context, "Collecting…", 12, textBrush, typeface,
                PadLeft + 8, PadTop + 8, 200, TextAlignment.Left);
            return;
        }

        var samples = _items.ToList();

        // ---- fan level step line ----
        var stepGeo = new StreamGeometry();
        using (var sg = stepGeo.Open())
        {
            sg.BeginFigure(new Point(XForAge(samples[0].AgeSeconds, plotW), YForLevel(samples[0].FanLevel, plotH)), false);
            for (var i = 1; i < samples.Count; i++)
            {
                var x = XForAge(samples[i].AgeSeconds, plotW);
                var y = YForLevel(samples[i].FanLevel, plotH);
                var prevY = YForLevel(samples[i - 1].FanLevel, plotH);
                sg.LineTo(new Point(x, prevY));
                sg.LineTo(new Point(x, y));
            }
            sg.EndFigure(false);
        }
        using (context.PushOpacity(0.75))
        {
            context.DrawGeometry(null, new Pen(levelBrush, 1.6, lineJoin: PenLineJoin.Round), stepGeo);
        }

        // ---- temperature filled area + stroke ----
        var bottom = PadTop + plotH;
        var areaGeo = new StreamGeometry();
        using (var ag = areaGeo.Open())
        {
            ag.BeginFigure(new Point(XForAge(samples[0].AgeSeconds, plotW), bottom), true);
            ag.LineTo(new Point(XForAge(samples[0].AgeSeconds, plotW), YForTemp(samples[0].CpuTempC, plotH)));
            for (var i = 1; i < samples.Count; i++)
            {
                ag.LineTo(new Point(XForAge(samples[i].AgeSeconds, plotW), YForTemp(samples[i].CpuTempC, plotH)));
            }
            ag.LineTo(new Point(XForAge(samples[^1].AgeSeconds, plotW), bottom));
            ag.EndFigure(true);
        }

        var areaFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x40, 0xFF, 0x6B, 0x5C), 0),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0x6B, 0x5C), 1),
            },
        };
        context.DrawGeometry(areaFill, null, areaGeo);

        var lineGeo = new StreamGeometry();
        using (var lg = lineGeo.Open())
        {
            lg.BeginFigure(new Point(XForAge(samples[0].AgeSeconds, plotW), YForTemp(samples[0].CpuTempC, plotH)), false);
            for (var i = 1; i < samples.Count; i++)
            {
                lg.LineTo(new Point(XForAge(samples[i].AgeSeconds, plotW), YForTemp(samples[i].CpuTempC, plotH)));
            }
            lg.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(tempBrush, 2, lineJoin: PenLineJoin.Round), lineGeo);

        // ---- current value marker ----
        var last = samples[^1];
        var lx = XForAge(last.AgeSeconds, plotW);
        var ly = YForTemp(last.CpuTempC, plotH);
        context.DrawEllipse(tempBrush, new Pen(bgStrongBrush, 2), new Point(lx, ly), 4.5, 4.5);

        // ---- x axis labels ----
        var labels = new (double Age, string Text)[]
        {
            (300, "5 min"), (240, "4 min"), (180, "3 min"),
            (120, "2 min"), (60, "1 min"), (0, "now"),
        };

        foreach (var (age, label) in labels)
        {
            var x = XForAge(age, plotW);
            var (alignment, width, offset) = age switch
            {
                300 => (TextAlignment.Left, 46.0, 0.0),
                0 => (TextAlignment.Right, 46.0, -46.0),
                _ => (TextAlignment.Center, 40.0, -20.0),
            };
            DrawText(context, label, 10, textBrush, typeface, x + offset, PadTop + plotH + 5, width, alignment);
        }
    }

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
        var slot = FanLevels.SlotIndex(level);
        var fraction = slot / 8.0;
        var usable = plotH * 0.45;
        return PadTop + plotH - (fraction * usable);
    }

    private static void DrawText(
        DrawingContext context, string text, double size, IBrush brush, Typeface typeface,
        double x, double y, double width, TextAlignment align)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush)
        {
            MaxTextWidth = width,
            TextAlignment = align,
        };
        context.DrawText(ft, new Point(x, y));
    }
}
