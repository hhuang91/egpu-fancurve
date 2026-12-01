using System.Drawing.Drawing2D;
using EgpuFanCurve.Core;

namespace EgpuFanCurve;

/// <summary>
/// Interactive temperature → RPM curve. Drag a point to move it, double-click empty space to add
/// one, right-click a point to remove it. Shows the live temperature and current target.
/// </summary>
internal sealed class CurveEditor : Control
{
    private const double TempSnap = 1;
    private const int RpmSnap = 50;

    private List<CurvePoint> _points = [];
    private TempSource _source = TempSource.Gpu;
    private int _minRpm = 1000;
    private int _maxRpm = 2800;
    private double? _liveTemperature;
    private int? _liveRpm;
    private bool _curveActive = true;
    private int _dragIndex = -1;
    private int _hoverIndex = -1;
    private (double Min, double Max)? _frozenTempAxis;

    /// <summary>Raised after the user finishes a change (drag released, point added or removed).</summary>
    public event EventHandler? PointsCommitted;

    public CurveEditor()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = SystemColors.Window;
        MinimumSize = new Size(320, 200);
    }

    public IReadOnlyList<CurvePoint> Points => _points;

    public TempSource Source => _source;

    public void SetCurve(IEnumerable<CurvePoint> points, TempSource source)
    {
        if (_dragIndex >= 0) return; // never replace points under the mouse
        _points = points.OrderBy(p => p.Temperature).ToList();
        _source = source;
        _hoverIndex = -1;
        Invalidate();
    }

    public void SetRange(int minRpm, int maxRpm)
    {
        if (minRpm <= 0 || maxRpm <= minRpm || (minRpm == _minRpm && maxRpm == _maxRpm)) return;
        _minRpm = minRpm;
        _maxRpm = maxRpm;
        Invalidate();
    }

    /// <summary>Live marker: current temperature of this curve's source and the target it produces.</summary>
    public void SetLive(double? temperature, int? targetRpm, bool curveActive)
    {
        if (_liveTemperature == temperature && _liveRpm == targetRpm && _curveActive == curveActive) return;
        _liveTemperature = temperature;
        _liveRpm = targetRpm;
        _curveActive = curveActive;
        Invalidate();
    }

    private float DpiScale => DeviceDpi / 96f;

    private (double Min, double Max) TempAxis
    {
        get
        {
            if (_frozenTempAxis is { } frozen) return frozen;
            double min = _source == TempSource.Gpu ? 30 : 20;
            double max = _source == TempSource.Gpu ? 95 : 70;
            if (_points.Count > 0)
            {
                min = Math.Min(min, Math.Floor((_points[0].Temperature - 5) / 5) * 5);
                max = Math.Max(max, Math.Ceiling((_points[^1].Temperature + 5) / 5) * 5);
            }
            return (min, max);
        }
    }

    private (double Min, double Max) RpmAxis =>
        (Math.Floor((_minRpm - 200) / 200.0) * 200, Math.Ceiling((_maxRpm + 200) / 200.0) * 200);

    private Rectangle Plot
    {
        get
        {
            float s = DpiScale;
            int left = (int)(54 * s), right = (int)(16 * s), top = (int)(14 * s), bottom = (int)(38 * s);
            return new Rectangle(left, top, Math.Max(10, Width - left - right), Math.Max(10, Height - top - bottom));
        }
    }

    private PointF ToScreen(double temperature, double rpm)
    {
        var plot = Plot;
        var (tMin, tMax) = TempAxis;
        var (rMin, rMax) = RpmAxis;
        float x = plot.Left + (float)((temperature - tMin) / (tMax - tMin) * plot.Width);
        float y = plot.Bottom - (float)((rpm - rMin) / (rMax - rMin) * plot.Height);
        return new PointF(x, y);
    }

    private (double Temperature, double Rpm) FromScreen(Point point)
    {
        var plot = Plot;
        var (tMin, tMax) = TempAxis;
        var (rMin, rMax) = RpmAxis;
        double t = tMin + (point.X - plot.Left) / (double)plot.Width * (tMax - tMin);
        double r = rMin + (plot.Bottom - point.Y) / (double)plot.Height * (rMax - rMin);
        return (t, r);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var plot = Plot;
        var (tMin, tMax) = TempAxis;
        var (rMin, rMax) = RpmAxis;
        float s = DpiScale;
        bool enabled = Enabled;
        Color textColor = enabled ? ForeColor : SystemColors.GrayText;
        Color lineColor = enabled && _curveActive ? AppIcon.AccentDark : Color.FromArgb(150, 150, 150);
        Color fillColor = enabled && _curveActive ? Color.FromArgb(50, AppIcon.Accent) : Color.FromArgb(30, 128, 128, 128);

        using var gridPen = new Pen(Color.FromArgb(228, 228, 228));
        using var axisPen = new Pen(Color.FromArgb(170, 170, 170));
        using var textBrush = new SolidBrush(textColor);
        using var outOfRange = new SolidBrush(Color.FromArgb(18, 0, 0, 0));
        var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
        var rightAligned = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };

        // Shade speeds the device cannot run.
        float yMin = ToScreen(tMin, _minRpm).Y, yMax = ToScreen(tMin, _maxRpm).Y;
        g.FillRectangle(outOfRange, plot.Left, yMin, plot.Width, plot.Bottom - yMin);
        g.FillRectangle(outOfRange, plot.Left, plot.Top, plot.Width, yMax - plot.Top);

        // Grid and labels.
        for (double t = Math.Ceiling(tMin / 5) * 5; t <= tMax + 0.001; t += 5)
        {
            float x = ToScreen(t, rMin).X;
            g.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
            if (t % 10 == 0) g.DrawString($"{t:0}°", Font, textBrush, x, plot.Bottom + 4 * s, centered);
        }
        int rpmStep = plot.Height / ((rMax - rMin) / 200) < Font.Height * 1.3 ? 400 : 200;
        for (double r = Math.Ceiling(rMin / 200) * 200; r <= rMax + 0.001; r += 200)
        {
            float y = ToScreen(tMin, r).Y;
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            if (r % rpmStep == 0) g.DrawString($"{r:0}", Font, textBrush, plot.Left - 6 * s, y, rightAligned);
        }
        g.DrawRectangle(axisPen, plot);
        string axisTitle = _source == TempSource.Gpu ? "GPU temperature (°C)" : "Chassis temperature (°C)";
        g.DrawString(axisTitle, Font, textBrush, plot.Left + plot.Width / 2f, plot.Bottom + 4 * s + Font.Height, centered);
        g.DrawString("RPM", Font, textBrush, 4 * s, 0);

        if (_points.Count > 0)
        {
            g.SetClip(plot);
            DrawCurve(g, tMin, tMax, lineColor, fillColor, s);
            g.ResetClip();
            DrawLiveMarker(g, plot, s);
            DrawPoints(g, lineColor, s);
        }
    }

    private void DrawCurve(Graphics g, double tMin, double tMax, Color lineColor, Color fillColor, float s)
    {
        var (rMin, _) = RpmAxis;

        // Lead-in below the first point follows Synapse's implicit start (1000 RPM at 20/30 °C).
        var lead = new List<PointF>();
        double first = _points[0].Temperature;
        double step = (tMax - tMin) / 200;
        for (double t = tMin; t < first; t += step)
            lead.Add(ToScreen(t, FanCurve.Evaluate(t, _points, _source) ?? FanCurve.ImplicitRpm));
        lead.Add(ToScreen(first, _points[0].Rpm));

        var main = _points.Select(p => ToScreen(p.Temperature, p.Rpm)).ToList();
        main.Add(ToScreen(tMax, _points[^1].Rpm)); // held above the last point

        var outline = lead.Concat(main).ToList();
        using (var fill = new SolidBrush(fillColor))
        {
            var area = new List<PointF>(outline)
            {
                ToScreen(tMax, rMin),
                ToScreen(tMin, rMin),
            };
            g.FillPolygon(fill, area.ToArray());
        }

        using var dashed = new Pen(lineColor, 1.5f * s) { DashStyle = DashStyle.Dash };
        if (lead.Count > 1) g.DrawLines(dashed, lead.ToArray());
        using var solid = new Pen(lineColor, 2.2f * s) { LineJoin = LineJoin.Round };
        if (main.Count > 1) g.DrawLines(solid, main.ToArray());
    }

    private void DrawLiveMarker(Graphics g, Rectangle plot, float s)
    {
        if (_liveTemperature is not double temp) return;
        var (tMin, tMax) = TempAxis;
        if (temp < tMin || temp > tMax) return;
        var markerColor = Color.FromArgb(230, 120, 20);
        float x = ToScreen(temp, 0).X;
        using var pen = new Pen(Color.FromArgb(170, markerColor), 1.2f * s) { DashStyle = DashStyle.Dot };
        g.DrawLine(pen, x, plot.Top, x, plot.Bottom);
        if (_curveActive && _liveRpm is int rpm)
        {
            var p = ToScreen(temp, rpm);
            float r = 5 * s;
            using var brush = new SolidBrush(markerColor);
            g.FillEllipse(brush, p.X - r, p.Y - r, 2 * r, 2 * r);
        }
    }

    private void DrawPoints(Graphics g, Color lineColor, float s)
    {
        using var fill = new SolidBrush(BackColor);
        using var pen = new Pen(lineColor, 2f * s);
        using var activeFill = new SolidBrush(lineColor);
        for (int i = 0; i < _points.Count; i++)
        {
            var p = ToScreen(_points[i].Temperature, _points[i].Rpm);
            bool active = i == _dragIndex || i == _hoverIndex;
            float r = (active ? 6.5f : 5f) * s;
            g.FillEllipse(active ? activeFill : fill, p.X - r, p.Y - r, 2 * r, 2 * r);
            g.DrawEllipse(pen, p.X - r, p.Y - r, 2 * r, 2 * r);
        }

        int label = _dragIndex >= 0 ? _dragIndex : _hoverIndex;
        if (label < 0) return;
        var point = _points[label];
        string text = $"{point.Temperature:0.#} °C · {point.Rpm} RPM";
        var at = ToScreen(point.Temperature, point.Rpm);
        var size = g.MeasureString(text, Font);
        float x = Math.Clamp(at.X - size.Width / 2, 2, Width - size.Width - 2);
        float y = at.Y - size.Height - 10 * s;
        if (y < 2) y = at.Y + 10 * s;
        var box = new RectangleF(x - 4 * s, y - 2 * s, size.Width + 8 * s, size.Height + 4 * s);
        using var boxBrush = new SolidBrush(Color.FromArgb(235, 40, 40, 40));
        g.FillRectangle(boxBrush, box);
        g.DrawString(text, Font, Brushes.White, x, y);
    }

    private int HitTest(Point location)
    {
        float radius = 9 * DpiScale;
        int best = -1;
        float bestDistance = radius * radius;
        for (int i = 0; i < _points.Count; i++)
        {
            var p = ToScreen(_points[i].Temperature, _points[i].Rpm);
            float dx = p.X - location.X, dy = p.Y - location.Y;
            float d = dx * dx + dy * dy;
            if (d <= bestDistance)
            {
                best = i;
                bestDistance = d;
            }
        }
        return best;
    }

    private int SnapRpm(double rpm) => (int)Math.Clamp(Math.Round(rpm / RpmSnap) * RpmSnap, _minRpm, _maxRpm);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int hit = HitTest(e.Location);
        if (hit < 0) return;
        if (e.Button == MouseButtons.Left)
        {
            _frozenTempAxis = TempAxis;
            _dragIndex = hit;
            Capture = true;
            Invalidate();
        }
        else if (e.Button == MouseButtons.Right && _points.Count > 2)
        {
            _points.RemoveAt(hit);
            _hoverIndex = -1;
            Invalidate();
            PointsCommitted?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragIndex >= 0)
        {
            var (t, rpm) = FromScreen(e.Location);
            var (tMin, tMax) = TempAxis;
            double lo = _dragIndex > 0 ? _points[_dragIndex - 1].Temperature + TempSnap : tMin;
            double hi = _dragIndex < _points.Count - 1 ? _points[_dragIndex + 1].Temperature - TempSnap : tMax;
            double temperature = lo <= hi
                ? Math.Clamp(Math.Round(t / TempSnap) * TempSnap, lo, hi)
                : _points[_dragIndex].Temperature;
            _points[_dragIndex] = new CurvePoint(temperature, SnapRpm(rpm));
            Invalidate();
            return;
        }

        int hit = HitTest(e.Location);
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        _frozenTempAxis = null;
        Capture = false;
        Invalidate();
        PointsCommitted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left || HitTest(e.Location) >= 0 || !Plot.Contains(e.Location)) return;
        var (t, rpm) = FromScreen(e.Location);
        double temperature = Math.Round(t / TempSnap) * TempSnap;
        if (_points.Any(p => Math.Abs(p.Temperature - temperature) < TempSnap)) return;
        _points.Add(new CurvePoint(temperature, SnapRpm(rpm)));
        _points.Sort((a, b) => a.Temperature.CompareTo(b.Temperature));
        Invalidate();
        PointsCommitted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex < 0 || _dragIndex >= 0) return;
        _hoverIndex = -1;
        Invalidate();
    }
}
