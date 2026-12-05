using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ThinkFan.App.Models;
using ThinkFan.Ipc;

namespace ThinkFan.App.Controls;

/// <summary>
/// FanControl-style multi-point percentage curve editor rendered with Avalonia <see cref="DrawingContext"/>.
/// X axis = temperature (20–120 °C), left Y axis = speed (0–100 %), right Y axis = translated
/// ThinkPad EC levels (L0–L7 and DIS = 0x40). Left-click empty space adds a point, drag moves
/// (TempC, Percent), right-click removes a point.
/// </summary>
public sealed class CurveEditor : Control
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
        ClipToBounds = true;
    }

    public event EventHandler<(IReadOnlyList<CurvePoint> Points, int SelectedIndex)>? PointsChanged;
    public event EventHandler<int>? SelectionChanged;
    public event EventHandler<(int Index, double TempC, double Percent)>? PointDragging;

    public double CurrentTempC { get; set; } = 46;
    public bool ShowCurrentMarker { get; set; }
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
                InvalidateVisual();
            }
        }
    }

    public void SetPoints(IEnumerable<CurvePoint> points, int selectedIndex = 0)
    {
        _points.Clear();
        _points.AddRange(points.OrderBy(p => p.TempC).Select(p => p.Clone()));
        _selectedIndex = _points.Count == 0 ? -1 : Math.Clamp(selectedIndex, 0, _points.Count - 1);
        InvalidateVisual();
    }

    public void Redraw() => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 120 || h < 100) return;

        var plotW = w - PadLeft - PadRight;
        var plotH = h - PadTop - PadBottom;
        if (plotW <= 20 || plotH <= 20) return;

        // Transparent hit-test surface
        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h));

        var gridBrush = App.GetBrush("TfGridBrush");
        var textBrush = App.GetBrush("TfTextTertiaryBrush");
        var accentBrush = App.GetBrush("TfAccentBrush");
        var coolBrush = App.GetBrush("TfCoolBrush");
        var hotBrush = App.GetBrush("TfHotBrush");
        var primaryTextBrush = App.GetBrush("TfTextPrimaryBrush");
        var cardStrongBrush = App.GetBrush("TfCardBackgroundStrongBrush");

        var solidGridPen = new Pen(gridBrush, 1);
        var dashedGridPen = new Pen(gridBrush, 1, new DashStyle([3, 4], 0));
        var typeface = new Typeface(FontFamily.Default);

        // ---- Left Y grid + percentage labels (0..100 %) ----
        for (var pct = 0; pct <= 100; pct += 10)
        {
            var y = YForPercent(pct, plotH);
            context.DrawLine(pct is 0 or 100 ? solidGridPen : dashedGridPen,
                new Point(PadLeft, y), new Point(PadLeft + plotW, y));

            var labelText = pct == 100 ? "100%" : $"{pct}";
            DrawText(context, labelText, 10, textBrush, typeface, 2, y - 7, PadLeft - 8, TextAlignment.Right);
        }

        // ---- Right Y axis: translated EC levels (L0..L7, DIS) ----
        foreach (var raw in FanLevels.Supported)
        {
            var pct = FanCurvePolicy.EcLevelToPercent(raw);
            var y = YForPercent(pct, plotH);
            DrawText(context, FanLevels.ShortLabel(raw), 9.5, textBrush, typeface,
                PadLeft + plotW + 6, y - 7, PadRight - 8, TextAlignment.Left);
        }

        // ---- X grid + temp labels (20..120 °C) ----
        for (var t = 20; t <= 120; t += 10)
        {
            var x = XFor(t, plotW);
            context.DrawLine(dashedGridPen, new Point(x, PadTop), new Point(x, PadTop + plotH));
            var xText = t == 120 ? "120°" : $"{t}";
            DrawText(context, xText, 10, textBrush, typeface, x - 16, PadTop + plotH + 5, 32, TextAlignment.Center);
        }

        // ---- Failsafe band above critical threshold ----
        var fsX = XFor(FailsafeTempC, plotW);
        var fsBandW = Math.Max(0, PadLeft + plotW - fsX);
        if (fsBandW > 0)
        {
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0x6B, 0x5C)),
                new Rect(fsX, PadTop, fsBandW, plotH));
        }

        context.DrawLine(new Pen(hotBrush, 1.3, new DashStyle([4, 4], 0)),
            new Point(fsX, PadTop), new Point(fsX, PadTop + plotH));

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
        DrawText(context, fsText, 9.5, hotBrush, typeface, fsLabelLeft, PadTop + plotH - 18, fsBoxW, fsAlign);

        if (_points.Count >= 1)
        {
            var dtos = _points.Select(p => p.ToDto()).ToArray();

            // ---- Translated EC discrete step preview ----
            var stepGeo = new StreamGeometry();
            using (var sg = stepGeo.Open())
            {
                var firstLvlPct = FanCurvePolicy.EcLevelToPercent(FanCurvePolicy.PercentToEcLevel(dtos[0].Percent));
                sg.BeginFigure(new Point(PadLeft, YForPercent(firstLvlPct, plotH)), false);
                var prevLvlPct = firstLvlPct;
                for (var temp = MinTemp; temp <= MaxTemp; temp += 0.5)
                {
                    var lvlPct = FanCurvePolicy.EcLevelToPercent(
                        FanCurvePolicy.PercentToEcLevel(FanCurvePolicy.EvaluatePercent(dtos, temp)));
                    if (Math.Abs(lvlPct - prevLvlPct) > 0.01)
                    {
                        var sx = XFor(temp, plotW);
                        sg.LineTo(new Point(sx, YForPercent(prevLvlPct, plotH)));
                        sg.LineTo(new Point(sx, YForPercent(lvlPct, plotH)));
                        prevLvlPct = lvlPct;
                    }
                }
                sg.LineTo(new Point(PadLeft + plotW, YForPercent(prevLvlPct, plotH)));
                sg.EndFigure(false);
            }
            using (context.PushOpacity(0.55))
            {
                context.DrawGeometry(null, new Pen(coolBrush, 1.2, new DashStyle([2, 2], 0)), stepGeo);
            }

            // ---- Filled area under piecewise-linear % curve ----
            var bottomY = PadTop + plotH;
            var areaGeo = new StreamGeometry();
            using (var ag = areaGeo.Open())
            {
                ag.BeginFigure(new Point(PadLeft, bottomY), true);
                ag.LineTo(new Point(PadLeft, YForPercent(_points[0].Percent, plotH)));
                foreach (var p in _points)
                {
                    ag.LineTo(new Point(XFor(p.TempC, plotW), YForPercent(p.Percent, plotH)));
                }
                ag.LineTo(new Point(PadLeft + plotW, YForPercent(_points[^1].Percent, plotH)));
                ag.LineTo(new Point(PadLeft + plotW, bottomY));
                ag.EndFigure(true);
            }
            var areaFill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x36, 0x5C, 0xA9, 0xFF), 0),
                    new GradientStop(Color.FromArgb(0x04, 0x5C, 0xA9, 0xFF), 1),
                },
            };
            context.DrawGeometry(areaFill, null, areaGeo);

            // ---- Piecewise-linear % curve line ----
            var lineGeo = new StreamGeometry();
            using (var lg = lineGeo.Open())
            {
                lg.BeginFigure(new Point(PadLeft, YForPercent(_points[0].Percent, plotH)), false);
                foreach (var p in _points)
                {
                    lg.LineTo(new Point(XFor(p.TempC, plotW), YForPercent(p.Percent, plotH)));
                }
                lg.LineTo(new Point(PadLeft + plotW, YForPercent(_points[^1].Percent, plotH)));
                lg.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(accentBrush, 2.2, lineJoin: PenLineJoin.Round), lineGeo);

            // ---- Live operating-point ring on curve ----
            if (ShowCurrentMarker)
            {
                var clampedTemp = Math.Clamp(CurrentTempC, MinTemp, MaxTemp);
                var nowPct = FanCurvePolicy.EvaluatePercent(dtos, clampedTemp);
                var nowLvl = FanCurvePolicy.PercentToEcLevel(nowPct);
                var nowX = XFor(clampedTemp, plotW);
                var nowY = YForPercent(nowPct, plotH);

                using (context.PushOpacity(0.65))
                {
                    context.DrawLine(new Pen(coolBrush, 1.0, new DashStyle([2, 3], 0)),
                        new Point(nowX, PadTop), new Point(nowX, PadTop + plotH));
                }

                context.DrawEllipse(null, new Pen(primaryTextBrush, 1.6, new DashStyle([2, 2], 0)),
                    new Point(nowX, nowY), 8.0, 8.0);

                var readout = $"{CurrentTempC:0}° · {nowPct:0}% → {FanLevels.ShortLabel(nowLvl)}";
                DrawText(context, readout, 10, coolBrush, typeface,
                    Math.Clamp(nowX - 52, PadLeft, PadLeft + plotW - 110), PadTop + 2, 110, TextAlignment.Center);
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
                using (context.PushOpacity(0.45))
                {
                    context.DrawEllipse(null, new Pen(accentBrush, 1.2), new Point(cx, cy), r + 3, r + 3);
                }
            }

            context.DrawEllipse(
                isSelected || isDragging ? accentBrush : cardStrongBrush,
                new Pen(isSelected ? primaryTextBrush : accentBrush, isSelected ? 2.0 : 1.8),
                new Point(cx, cy), r, r);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var point = e.GetCurrentPoint(this);
        var plotW = Bounds.Width - PadLeft - PadRight;
        var plotH = Bounds.Height - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0) return;

        if (point.Properties.IsRightButtonPressed)
        {
            if (_points.Count <= FanCurvePolicy.MinPoints) return;

            var rightHit = HitTestHandleIndex(point.Position, plotW, plotH);
            if (rightHit < 0) return;

            _points.RemoveAt(rightHit);
            _selectedIndex = Math.Clamp(rightHit, 0, _points.Count - 1);
            e.Handled = true;
            InvalidateVisual();
            RaiseChanged();
            return;
        }

        var hitIdx = HitTestHandleIndex(point.Position, plotW, plotH);
        if (hitIdx >= 0)
        {
            _selectedIndex = hitIdx;
            _dragging = _points[hitIdx];
            _movedDuringDrag = false;
            e.Pointer.Capture(this);
            e.Handled = true;
            SelectionChanged?.Invoke(this, _selectedIndex);
            InvalidateVisual();
            return;
        }

        if (_points.Count >= FanCurvePolicy.MaxPoints) return;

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
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
        RaiseChanged();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_dragging is null || !Equals(e.Pointer.Captured, this)) return;

        var pos = e.GetPosition(this);
        var plotW = Bounds.Width - PadLeft - PadRight;
        var plotH = Bounds.Height - PadTop - PadBottom;
        if (plotW <= 0 || plotH <= 0) return;

        var index = _points.IndexOf(_dragging);
        if (index < 0) return;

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
            InvalidateVisual();
        }

        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_dragging is null) return;

        e.Pointer.Capture(null);
        _dragging = null;
        e.Handled = true;
        InvalidateVisual();
        if (_movedDuringDrag)
        {
            RaiseChanged();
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
