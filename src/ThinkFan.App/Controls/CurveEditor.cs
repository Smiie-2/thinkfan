using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ThinkFan.App.Models;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ThinkFan.App.Controls;

/// <summary>
/// Draggable fan-curve editor. X axis = temperature (°C, 30-110), Y axis = fan level (0-7).
/// Points snap to whole levels; dragging is clamped so the curve stays well-formed.
/// Left-click empty space adds a point, right-click a point removes it.
/// </summary>
public sealed partial class CurveEditor : UserControl
{
    private const double PadLeft = 46;
    private const double PadRight = 18;
    private const double PadTop = 14;
    private const double PadBottom = 26;

    private const double MinTemp = FanCurve.MinTempC;
    private const double MaxTemp = FanCurve.MaxTempC;
    private const int MaxLevel = FanLevels.Max;

    private const double HandleRadius = 6.5;

    private readonly List<CurvePoint> _points = [];
    private readonly List<Ellipse> _handles = [];

    private CurvePoint? _dragging;

    public CurveEditor()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
    }

    /// <summary>Raised when the point set changes (drag end, add, or remove).</summary>
    public event EventHandler<IReadOnlyList<CurvePoint>>? PointsChanged;

    /// <summary>Live CPU temperature (°C) for the "now" marker.</summary>
    public double CurrentTempC { get; set; } = 46;

    /// <summary>False when the service has no valid temperature; the "now" marker is then hidden.</summary>
    public bool ShowCurrentMarker { get; set; } = true;

    /// <summary>
    /// When true, only the temperature at which level changes is editable: handles move
    /// horizontally only, levels stay 2 and 5, and clicking empty space does not add points.
    /// This is the honest editor for a service that writes only levels 2 and 5.
    /// </summary>
    public bool LevelLocked { get; set; }

    /// <summary>Minimum temperature a locked step may move to, °C.</summary>
    public double MinStepTempC { get; set; } = 45;

    /// <summary>Maximum temperature a locked step may move to, °C.</summary>
    public double MaxStepTempC { get; set; } = 75;

    /// <summary>The failsafe line temperature (see <see cref="Models.FanSafety"/>).</summary>
    public double FailsafeTempC { get; set; } = Models.FanSafety.ThresholdC;

    public IReadOnlyList<CurvePoint> Points => _points;

    public void SetPoints(IEnumerable<CurvePoint> points)
    {
        _points.Clear();
        _points.AddRange(points.OrderBy(p => p.TempC));
        Redraw();
    }

    public void Redraw()
    {
        var w = Host.ActualWidth;
        var h = Host.ActualHeight;
        if (w < 80 || h < 80)
        {
            return;
        }

        Host.Children.Clear();
        _handles.Clear();

        var plotW = w - PadLeft - PadRight;
        var plotH = h - PadTop - PadBottom;

        var gridBrush = Res("TfGridBrush");
        var textBrush = Res("TfTextTertiaryBrush");

        // ---- Y grid + level labels ----
        for (var lvl = 0; lvl <= MaxLevel; lvl++)
        {
            var y = YFor(lvl, plotH);
            Host.Children.Add(new Line
            {
                X1 = PadLeft, X2 = PadLeft + plotW, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = lvl == 0 ? null : [3, 4],
            });

            Host.Children.Add(Label($"L{lvl}", 10, textBrush, 4, y - 7, PadLeft - 10, 14,
                TextAlignment.Right));
        }

        // ---- X grid + temp labels ----
        for (var t = 30; t <= 110; t += 10)
        {
            var x = XFor(t, plotW);
            Host.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = PadTop, Y2 = PadTop + plotH,
                Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = [3, 4],
            });

            Host.Children.Add(Label($"{t}°", 10, textBrush, x - 16, PadTop + plotH + 5, 32, 14,
                TextAlignment.Center));
        }

        // ---- Failsafe band at the threshold temperature ----
        var fsX = XFor(FailsafeTempC, plotW);
        Host.Children.Add(new Rectangle
        {
            Width = Math.Max(0, PadLeft + plotW - fsX),
            Height = plotH,
            Fill = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0x6B, 0x5C)),
            Margin = new Thickness(fsX, PadTop, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        });

        Host.Children.Add(new Line
        {
            X1 = fsX, X2 = fsX, Y1 = PadTop, Y2 = PadTop + plotH,
            Stroke = Res("TfHotBrush"),
            StrokeThickness = 1.4,
            StrokeDashArray = [4, 4],
            IsHitTestVisible = false,
        });

        // Label the failsafe line. It sits near the right edge now, so flip it to the left
        // side of the line when there isn't room for the full text on the right.
        const string fsLabel = "{0} °C failsafe";
        var fsText = string.Format(fsLabel, FailsafeTempC);
        var fsTextW = 96.0;
        var fsLabelLeft = fsX + 6;
        var fsAlign = TextAlignment.Left;
        var fsBoxW = Math.Max(0, PadLeft + plotW - fsX - 8);

        if (fsBoxW < fsTextW)
        {
            fsLabelLeft = fsX - fsTextW - 6;
            fsBoxW = fsTextW;
            fsAlign = TextAlignment.Right;
        }

        Host.Children.Add(Label(fsText, 10, Res("TfHotBrush"),
            fsLabelLeft, PadTop + plotH - 22, fsBoxW, 14, fsAlign));

        // ---- The curve: step line through the points ----
        if (_points.Count >= 1)
        {
            var geo = new PathGeometry();
            var fig = new PathFigure
            {
                StartPoint = new Point(PadLeft, YFor(_points[0].Level, plotH)),
                IsClosed = false,
                IsFilled = false,
            };

            foreach (var p in _points)
            {
                var x = XFor(p.TempC, plotW);
                var y = YFor(p.Level, plotH);
                fig.Segments.Add(new LineSegment { Point = new Point(x, y) });
            }

            // Extend flat to the right edge so the last level is clearly in force.
            fig.Segments.Add(new LineSegment { Point = new Point(PadLeft + plotW, YFor(_points[^1].Level, plotH)) });

            geo.Figures.Add(fig);

            Host.Children.Add(new Path
            {
                Data = geo,
                Stroke = Res("TfAccentBrush"),
                StrokeThickness = 2.2,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            });
        }

        // ---- "now" marker ----
        if (ShowCurrentMarker)
        {
            var nowX = XFor(Math.Clamp(CurrentTempC, MinTemp, MaxTemp), plotW);
            Host.Children.Add(new Line
            {
                X1 = nowX, X2 = nowX, Y1 = PadTop - 4, Y2 = PadTop + plotH,
                Stroke = Res("TfCoolBrush"),
                StrokeThickness = 1.2,
                StrokeDashArray = [2, 3],
                IsHitTestVisible = false,
            });

            Host.Children.Add(Label($"{CurrentTempC:0}° now", 10, Res("TfCoolBrush"),
                Math.Clamp(nowX - 26, PadLeft, PadLeft + plotW - 52), PadTop + 2, 60, 14,
                TextAlignment.Center));
        }

        // ---- Draggable handles ----
        foreach (var p in _points)
        {
            var cx = XFor(p.TempC, plotW);
            var cy = YFor(p.Level, plotH);
            var isActive = ReferenceEquals(p, _dragging);

            var handle = new Ellipse
            {
                Width = HandleRadius * 2,
                Height = HandleRadius * 2,
                Fill = isActive ? Res("TfAccentBrush") : Res("TfCardBackgroundStrongBrush"),
                Stroke = Res("TfAccentBrush"),
                StrokeThickness = 2,
                Margin = new Thickness(cx - HandleRadius, cy - HandleRadius, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Tag = p,
            };

            ToolTipService.SetToolTip(handle, $"{p.TempC:0} °C → level {p.Level}");
            handle.PointerPressed += OnHandlePointerPressed;
            handle.PointerMoved += OnHandlePointerMoved;
            handle.PointerReleased += OnHandlePointerReleased;
            handle.PointerCanceled += OnHandlePointerReleased;
            handle.RightTapped += OnHandleRightTapped;

            Host.Children.Add(handle);
            _handles.Add(handle);
        }
    }

    private void OnHandlePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Ellipse { Tag: CurvePoint p } handle)
        {
            return;
        }

        var point = e.GetCurrentPoint(Host);
        if (point.Properties.IsRightButtonPressed)
        {
            return;
        }

        _dragging = p;
        handle.CapturePointer(e.Pointer);
        e.Handled = true;
        Redraw();
    }

    private void OnHandlePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging is null || sender is not Ellipse handle || !handle.PointerCaptures.Any())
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

        var newTemp = TempFor(pos.X, plotW);
        var newLevel = LevelFor(pos.Y, plotH);

        // Keep ordering valid: don't let a point cross its neighbours.
        var index = _points.IndexOf(_dragging);
        var minTemp = index > 0 ? _points[index - 1].TempC + 1 : MinTemp;
        var maxTemp = index < _points.Count - 1 ? _points[index + 1].TempC - 1 : MaxTemp;

        if (LevelLocked)
        {
            // Only the step temperature is user-editable; levels are fixed at 2 and 5.
            minTemp = Math.Max(minTemp, MinStepTempC);
            maxTemp = Math.Min(maxTemp, MaxStepTempC);
            _dragging.TempC = Math.Clamp(newTemp, minTemp, maxTemp);
        }
        else
        {
            _dragging.TempC = Math.Clamp(newTemp, minTemp, maxTemp);
            _dragging.Level = Math.Clamp(newLevel, 0, MaxLevel);
        }

        e.Handled = true;
        Redraw();
    }

    private void OnHandlePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging is null)
        {
            return;
        }

        if (sender is Ellipse handle)
        {
            handle.ReleasePointerCapture(e.Pointer);
        }

        _dragging = null;
        e.Handled = true;
        Redraw();
        RaiseChanged();
    }

    private void OnHandleRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (LevelLocked || sender is not Ellipse { Tag: CurvePoint p } || _points.Count <= 2)
        {
            return;
        }

        _points.Remove(p);
        e.Handled = true;
        Redraw();
        RaiseChanged();
    }

    /// <summary>Click empty plot space to insert a point at that position.</summary>
    private void OnCanvasTapped(object sender, TappedRoutedEventArgs e)
    {
        if (LevelLocked)
        {
            return;
        }

        var pos = e.GetPosition(Host);
        var plotW = Host.ActualWidth - PadLeft - PadRight;
        var plotH = Host.ActualHeight - PadTop - PadBottom;

        if (plotW <= 0 || plotH <= 0 || pos.X < PadLeft || pos.X > PadLeft + plotW)
        {
            return;
        }

        var temp = TempFor(pos.X, plotW);
        var level = LevelFor(pos.Y, plotH);

        // Ignore clicks too close to an existing point.
        if (_points.Any(p => Math.Abs(p.TempC - temp) < 1.5))
        {
            return;
        }

        var added = new CurvePoint(temp, level);
        _points.Add(added);
        _points.Sort((a, b) => a.TempC.CompareTo(b.TempC));

        Redraw();
        RaiseChanged();
        e.Handled = true;
    }

    private void RaiseChanged() => PointsChanged?.Invoke(this, _points.Select(p => p.Clone()).ToList());

    private double XFor(double tempC, double plotW)
    {
        var f = (tempC - MinTemp) / (MaxTemp - MinTemp);
        return PadLeft + (f * plotW);
    }

    private double TempFor(double x, double plotW)
    {
        var f = Math.Clamp((x - PadLeft) / plotW, 0, 1);
        var temp = MinTemp + (f * (MaxTemp - MinTemp));

        // Snap to whole degrees — this is a discrete controller, not an analogue one.
        return Math.Round(temp);
    }

    private double YFor(int level, double plotH)
    {
        var f = Math.Clamp(level, 0, MaxLevel) / (double)MaxLevel;
        return PadTop + plotH - (f * plotH);
    }

    private int LevelFor(double y, double plotH)
    {
        var f = Math.Clamp((PadTop + plotH - y) / plotH, 0, 1);
        return (int)Math.Round(f * MaxLevel);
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
