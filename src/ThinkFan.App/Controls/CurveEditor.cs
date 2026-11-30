using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ThinkFan.App.Models;
using ThinkFan.Ipc;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ThinkFan.App.Controls;

/// <summary>
/// FanControl-style multi-point percentage curve editor.
/// X axis = temperature (20–120 °C), left Y axis = speed (0–100 %), right Y axis = translated
/// ThinkPad EC levels (L0–L7 and DIS = 0x40). Left-click empty space adds a point, drag moves
/// (TempC, Percent), right-click removes a point.
/// </summary>
public sealed partial class CurveEditor : UserControl
{
    private const double PadLeft = 44;
    private const double PadRight = 38;
    private const double PadTop = 14;
    private const double PadBottom = 26;

    private const double MinTemp = FanCurve.MinTempC;
    private const double MaxTemp = FanCurve.MaxTempC;
    private const double HandleRadius = 5.5;
    private const double SelectedHandleRadius = 7.5;

    private readonly List<CurvePoint> _points = [];
    private CurvePoint? _dragging;
    private int _selectedIndex = -1;
    private bool _movedDuringDrag;

    public CurveEditor()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
    }

    /// <summary>Raised when the point list changes (drag end, add, or remove).</summary>
    public event EventHandler<(IReadOnlyList<CurvePoint> Points, int SelectedIndex)>? PointsChanged;

    /// <summary>Raised when a different handle is selected.</summary>
    public event EventHandler<int>? SelectionChanged;

    /// <summary>Raised continuously while dragging a handle so readouts update live.</summary>
    public event EventHandler<(int Index, double TempC, double Percent)>? PointDragging;

    /// <summary>Live sensor temperature (°C) for the operating-point marker.</summary>
    public double CurrentTempC { get; set; } = 46;

    /// <summary>False when the service has no valid temperature.</summary>
    public bool ShowCurrentMarker { get; set; }

    /// <summary>The failsafe line temperature (100 °C).</summary>
    public double FailsafeTempC { get; set; } = FanSafety.ThresholdC;

    public IReadOnlyList<CurvePoint> Points => _points;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = _points.Count == 0 ? -1 : Math.Clamp(value, 0, _points.Count - 1);
            if (_selectedIndex != clamped)
            {
                _selectedIndex = clamped;
                Redraw();
            }
        }
    }

    public void SetPoints(IEnumerable<CurvePoint> points, int selectedIndex = 0)
    {
        _points.Clear();
        _points.AddRange(points.OrderBy(p => p.TempC).Select(p => p.Clone()));
        _selectedIndex = _points.Count == 0 ? -1 : Math.Clamp(selectedIndex, 0, _points.Count - 1);
        Redraw();
    }

    public void Redraw()
    {
        var w = Host.ActualWidth;
        var h = Host.ActualHeight;
        if (w < 120 || h < 100)
        {
            return;
        }

        Host.Children.Clear();

        var plotW = w - PadLeft - PadRight;
        var plotH = h - PadTop - PadBottom;
        if (plotW <= 20 || plotH <= 20)
        {
            return;
        }

        var gridBrush = Res("TfGridBrush");
        var textBrush = Res("TfTextTertiaryBrush");
        var accentBrush = Res("TfAccentBrush");
        var coolBrush = Res("TfCoolBrush");

        // ---- Left Y grid + percentage labels (0..100 %) ----
        for (var pct = 0; pct <= 100; pct += 10)
        {
            var y = YForPercent(pct, plotH);
            Host.Children.Add(new Line
            {
                X1 = PadLeft, X2 = PadLeft + plotW, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = pct is 0 or 100 ? null : [3, 4],
                IsHitTestVisible = false,
            });

            var labelText = pct == 100 ? "100%" : $"{pct}";
            Host.Children.Add(Label(labelText, 10, textBrush, 2, y - 7, PadLeft - 8, 14,
                TextAlignment.Right));
        }

        // ---- Right Y axis: translated EC levels (L0..L7, DIS) ----
        foreach (var raw in FanLevels.Supported)
        {
            var pct = FanCurvePolicy.EcLevelToPercent(raw);
            var y = YForPercent(pct, plotH);
            Host.Children.Add(Label(FanLevels.ShortLabel(raw), 9.5, textBrush,
                PadLeft + plotW + 6, y - 7, PadRight - 8, 14, TextAlignment.Left));
        }

        // ---- X grid + temp labels (20..120 °C) ----
        for (var t = 20; t <= 120; t += 10)
        {
            var x = XFor(t, plotW);
            Host.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = PadTop, Y2 = PadTop + plotH,
                Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = [3, 4],
                IsHitTestVisible = false,
            });

            var xText = t == 120 ? "120°" : $"{t}";
            Host.Children.Add(Label(xText, 10, textBrush, x - 16, PadTop + plotH + 5, 32, 14,
                TextAlignment.Center));
        }

        // ---- Failsafe band above critical threshold ----
        var fsX = XFor(FailsafeTempC, plotW);
        Host.Children.Add(new Rectangle
        {
            Width = Math.Max(0, PadLeft + plotW - fsX),
            Height = plotH,
            Fill = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0x6B, 0x5C)),
            Margin = new Thickness(fsX, PadTop, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        });

        Host.Children.Add(new Line
        {
            X1 = fsX, X2 = fsX, Y1 = PadTop, Y2 = PadTop + plotH,
            Stroke = Res("TfHotBrush"),
            StrokeThickness = 1.3,
            StrokeDashArray = [4, 4],
            IsHitTestVisible = false,
        });

        var fsText = $"{FailsafeTempC:0} °C failsafe";
        const double fsTextW = 100.0;
        var fsBoxW = Math.Max(0, PadLeft + plotW - fsX - 8);
        var fsLabelLeft = fsX + 6;
        var fsAlign = TextAlignment.Left;
        if (fsBoxW < fsTextW)
        {
            fsLabelLeft = fsX - fsTextW - 6;
            fsBoxW = fsTextW;
            fsAlign = TextAlignment.Right;
        }

        Host.Children.Add(Label(fsText, 9.5, Res("TfHotBrush"),
            fsLabelLeft, PadTop + plotH - 18, fsBoxW, 14, fsAlign));

        if (_points.Count >= 1)
        {
            var dtos = _points.Select(p => p.ToDto()).ToArray();

            // ---- Translated EC discrete step preview ----
            var stepGeo = new PathGeometry();
            var firstLvlPct = FanCurvePolicy.EcLevelToPercent(FanCurvePolicy.PercentToEcLevel(dtos[0].Percent));
            var stepFig = new PathFigure
            {
                StartPoint = new Point(PadLeft, YForPercent(firstLvlPct, plotH)),
                IsClosed = false,
                IsFilled = false,
            };
            var prevLvlPct = firstLvlPct;
            for (var temp = MinTemp; temp <= MaxTemp; temp += 0.5)
            {
                var lvlPct = FanCurvePolicy.EcLevelToPercent(
                    FanCurvePolicy.PercentToEcLevel(FanCurvePolicy.EvaluatePercent(dtos, temp)));
                if (Math.Abs(lvlPct - prevLvlPct) > 0.01)
                {
                    var sx = XFor(temp, plotW);
                    stepFig.Segments.Add(new LineSegment { Point = new Point(sx, YForPercent(prevLvlPct, plotH)) });
                    stepFig.Segments.Add(new LineSegment { Point = new Point(sx, YForPercent(lvlPct, plotH)) });
                    prevLvlPct = lvlPct;
                }
            }

            stepFig.Segments.Add(new LineSegment { Point = new Point(PadLeft + plotW, YForPercent(prevLvlPct, plotH)) });
            stepGeo.Figures.Add(stepFig);

            Host.Children.Add(new Path
            {
                Data = stepGeo,
                Stroke = coolBrush,
                StrokeThickness = 1.2,
                StrokeDashArray = [2, 2],
                Opacity = 0.55,
                IsHitTestVisible = false,
            });

            // ---- Filled area under piecewise-linear % curve ----
            var areaGeo = new PathGeometry();
            var bottomY = PadTop + plotH;
            var areaFig = new PathFigure
            {
                StartPoint = new Point(PadLeft, bottomY),
                IsClosed = true,
                IsFilled = true,
            };
            areaFig.Segments.Add(new LineSegment { Point = new Point(PadLeft, YForPercent(_points[0].Percent, plotH)) });
            foreach (var p in _points)
            {
                areaFig.Segments.Add(new LineSegment { Point = new Point(XFor(p.TempC, plotW), YForPercent(p.Percent, plotH)) });
            }

            areaFig.Segments.Add(new LineSegment { Point = new Point(PadLeft + plotW, YForPercent(_points[^1].Percent, plotH)) });
            areaFig.Segments.Add(new LineSegment { Point = new Point(PadLeft + plotW, bottomY) });
            areaGeo.Figures.Add(areaFig);

            Host.Children.Add(new Path
            {
                Data = areaGeo,
                Fill = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x36, 0x5C, 0xA9, 0xFF), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0x04, 0x5C, 0xA9, 0xFF), Offset = 1 },
                    },
                },
                IsHitTestVisible = false,
            });

            // ---- Piecewise-linear % curve line ----
            var lineGeo = new PathGeometry();
            var lineFig = new PathFigure
            {
                StartPoint = new Point(PadLeft, YForPercent(_points[0].Percent, plotH)),
                IsClosed = false,
                IsFilled = false,
            };
            foreach (var p in _points)
            {
                lineFig.Segments.Add(new LineSegment { Point = new Point(XFor(p.TempC, plotW), YForPercent(p.Percent, plotH)) });
            }

            lineFig.Segments.Add(new LineSegment { Point = new Point(PadLeft + plotW, YForPercent(_points[^1].Percent, plotH)) });
            lineGeo.Figures.Add(lineFig);

            Host.Children.Add(new Path
            {
                Data = lineGeo,
                Stroke = accentBrush,
                StrokeThickness = 2.2,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            });

            // ---- Live operating-point ring on curve ----
            if (ShowCurrentMarker)
            {
                var clampedTemp = Math.Clamp(CurrentTempC, MinTemp, MaxTemp);
                var nowPct = FanCurvePolicy.EvaluatePercent(dtos, clampedTemp);
                var nowLvl = FanCurvePolicy.PercentToEcLevel(nowPct);
                var nowX = XFor(clampedTemp, plotW);
                var nowY = YForPercent(nowPct, plotH);

                Host.Children.Add(new Line
                {
                    X1 = nowX, X2 = nowX, Y1 = PadTop, Y2 = PadTop + plotH,
                    Stroke = coolBrush,
                    StrokeThickness = 1.0,
                    StrokeDashArray = [2, 3],
                    Opacity = 0.65,
                    IsHitTestVisible = false,
                });

                const double ringR = 8.0;
                Host.Children.Add(new Ellipse
                {
                    Width = ringR * 2,
                    Height = ringR * 2,
                    Stroke = Res("TfTextPrimaryBrush"),
                    StrokeThickness = 1.6,
                    StrokeDashArray = [2, 2],
                    Fill = new SolidColorBrush(Colors.Transparent),
                    Margin = new Thickness(nowX - ringR, nowY - ringR, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                });

                var readout = $"{CurrentTempC:0}° · {nowPct:0}% → {FanLevels.ShortLabel(nowLvl)}";
                Host.Children.Add(Label(readout, 10, coolBrush,
                    Math.Clamp(nowX - 52, PadLeft, PadLeft + plotW - 110), PadTop + 2, 110, 14,
                    TextAlignment.Center));
            }
        }

        // ---- Interactive handles ----
        for (var i = 0; i < _points.Count; i++)
        {
            var p = _points[i];
            var cx = XFor(p.TempC, plotW);
            var cy = YForPercent(p.Percent, plotH);
            var isSelected = i == _selectedIndex;
            var isDragging = ReferenceEquals(p, _dragging);
            var r = isSelected ? SelectedHandleRadius : HandleRadius;

            if (isSelected)
            {
                Host.Children.Add(new Ellipse
                {
                    Width = (r + 3) * 2,
                    Height = (r + 3) * 2,
                    Stroke = accentBrush,
                    StrokeThickness = 1.2,
                    Opacity = 0.45,
                    Margin = new Thickness(cx - r - 3, cy - r - 3, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                });
            }

            var handle = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Fill = isSelected || isDragging ? accentBrush : Res("TfCardBackgroundStrongBrush"),
                Stroke = isSelected ? Res("TfTextPrimaryBrush") : accentBrush,
                StrokeThickness = isSelected ? 2.0 : 1.8,
                Margin = new Thickness(cx - r, cy - r, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
            };

            Host.Children.Add(handle);
        }
    }

    private int HitTestHandleIndex(Point pos, double plotW, double plotH)
    {
        var bestIdx = -1;
        var bestDistSq = 16.0 * 16.0;
        for (var i = 0; i < _points.Count; i++)
        {
            var dx = pos.X - XFor(_points[i].TempC, plotW);
            var dy = pos.Y - YForPercent(_points[i].Percent, plotH);
            var distSq = (dx * dx) + (dy * dy);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    private void OnHostPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Host);
        if (point.Properties.IsRightButtonPressed)
        {
            return;
        }

        var plotW = Host.ActualWidth - PadLeft - PadRight;
        var plotH = Host.ActualHeight - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0)
        {
            return;
        }

        var hitIdx = HitTestHandleIndex(point.Position, plotW, plotH);
        if (hitIdx >= 0)
        {
            _selectedIndex = hitIdx;
            _dragging = _points[hitIdx];
            _movedDuringDrag = false;
            Host.CapturePointer(e.Pointer);
            e.Handled = true;
            SelectionChanged?.Invoke(this, _selectedIndex);
            Redraw();
            return;
        }

        // Click on empty plot space adds a new point
        if (_points.Count >= FanCurvePolicy.MaxPoints)
        {
            return;
        }

        if (point.Position.X < PadLeft || point.Position.X > PadLeft + plotW ||
            point.Position.Y < PadTop || point.Position.Y > PadTop + plotH)
        {
            return;
        }

        var temp = TempFor(point.Position.X, plotW);
        var pct = PercentFor(point.Position.Y, plotH);
        if (_points.Any(p => Math.Abs(p.TempC - temp) < FanCurvePolicy.MinPointSpacingC))
        {
            return;
        }

        var added = new CurvePoint(temp, pct);
        _points.Add(added);
        _points.Sort((a, b) => a.TempC.CompareTo(b.TempC));
        _selectedIndex = _points.IndexOf(added);
        _dragging = added;
        _movedDuringDrag = true;
        Host.CapturePointer(e.Pointer);
        e.Handled = true;
        Redraw();
        RaiseChanged();
    }

    private void OnHostPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging is null || Host.PointerCaptures is null || Host.PointerCaptures.Count == 0)
        {
            return;
        }

        var pos = e.GetCurrentPoint(Host).Position;
        var plotW = Host.ActualWidth - PadLeft - PadRight;
        var plotH = Host.ActualHeight - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0)
        {
            return;
        }

        var index = _points.IndexOf(_dragging);
        if (index < 0)
        {
            return;
        }

        var minTemp = index > 0 ? _points[index - 1].TempC + FanCurvePolicy.MinPointSpacingC : MinTemp;
        var maxTemp = index < _points.Count - 1 ? _points[index + 1].TempC - FanCurvePolicy.MinPointSpacingC : MaxTemp;

        var newTemp = Math.Clamp(TempFor(pos.X, plotW), minTemp, maxTemp);
        var newPct = Math.Clamp(PercentFor(pos.Y, plotH), 0.0, 100.0);

        if (Math.Abs(newTemp - _dragging.TempC) > 0.05 || Math.Abs(newPct - _dragging.Percent) > 0.05)
        {
            _movedDuringDrag = true;
            _dragging.TempC = newTemp;
            _dragging.Percent = newPct;
            PointDragging?.Invoke(this, (index, newTemp, newPct));
            Redraw();
        }

        e.Handled = true;
    }

    private void OnHostPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging is null)
        {
            return;
        }

        Host.ReleasePointerCapture(e.Pointer);
        _dragging = null;
        e.Handled = true;
        Redraw();
        if (_movedDuringDrag)
        {
            RaiseChanged();
        }
    }

    private void OnHostRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_points.Count <= FanCurvePolicy.MinPoints)
        {
            return;
        }

        var plotW = Host.ActualWidth - PadLeft - PadRight;
        var plotH = Host.ActualHeight - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0)
        {
            return;
        }

        var hitIdx = HitTestHandleIndex(e.GetPosition(Host), plotW, plotH);
        if (hitIdx < 0)
        {
            return;
        }

        _points.RemoveAt(hitIdx);
        _selectedIndex = Math.Clamp(hitIdx, 0, _points.Count - 1);
        e.Handled = true;
        Redraw();
        RaiseChanged();
    }

    private void OnCanvasTapped(object sender, TappedRoutedEventArgs e)
    {
        // Handled in OnHostPointerPressed so click + drag works in a single gesture.
    }

    private void RaiseChanged() =>
        PointsChanged?.Invoke(this, (_points.Select(p => p.Clone()).ToList(), _selectedIndex));

    private static double XFor(double tempC, double plotW)
    {
        var f = (tempC - MinTemp) / (MaxTemp - MinTemp);
        return PadLeft + (Math.Clamp(f, 0, 1) * plotW);
    }

    private static double TempFor(double x, double plotW)
    {
        var f = Math.Clamp((x - PadLeft) / plotW, 0, 1);
        return Math.Round(MinTemp + (f * (MaxTemp - MinTemp)), 0);
    }

    private static double YForPercent(double percent, double plotH)
    {
        var f = Math.Clamp(percent, 0.0, 100.0) / 100.0;
        return PadTop + plotH - (f * plotH);
    }

    private static double PercentFor(double y, double plotH)
    {
        var f = Math.Clamp((PadTop + plotH - y) / plotH, 0, 1);
        return Math.Round(f * 100.0, 0);
    }

    private static TextBlock Label(string text, double size, Brush brush, double x, double y,
        double width, double height, TextAlignment align) => new()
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
        IsHitTestVisible = false,
    };

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
