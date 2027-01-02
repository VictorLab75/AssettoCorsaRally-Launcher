using System.Globalization;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace AcrLauncher.App;

/// <summary>
/// The stage map of the Pacenotes page: the stage's real road line, the calls at their distance, the picked call's
/// stretch of road in red with a dot to drag it along the road, and the whole stage in an inset. Zoomed on the picked
/// call (<see cref="PacenoteMapState.ViewM"/>), or the whole stage. The mouse wheel zooms, dragging the map off a call
/// moves it, dragging with the right button orbits it like a 3D viewer (sideways turns it, up and down tilts it, never
/// under the ground), a double click on the road adds a call there (a faint dot shows the spot under the mouse), and a
/// click (or drag) in the inset jumps there. The camera's turn and tilt are <see cref="PacenoteMapState.Heading"/> and
/// <see cref="PacenoteMapState.Pitch"/> (0: straight down, the Top view button).
/// </summary>
public sealed partial class StageMapControl : Control
{
    public static readonly StyledProperty<PacenoteMapState?> StateProperty =
        AvaloniaProperty.Register<StageMapControl, PacenoteMapState?>(nameof(State));

    public PacenoteMapState? State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }

    static readonly IBrush Road = new SolidColorBrush(Color.Parse("#3A3B42"));
    static readonly IBrush RoadEdge = new SolidColorBrush(Color.Parse("#55565E"));
    static readonly IBrush Faint = new SolidColorBrush(Color.Parse("#22FFFFFF"));
    static readonly IBrush Red = new SolidColorBrush(Color.Parse("#FF0018"));
    static readonly IBrush Pink = new SolidColorBrush(Color.Parse("#FF8C92"));
    static readonly IBrush Grey = new SolidColorBrush(Color.Parse("#8A8D94"));
    static readonly IBrush Label = new SolidColorBrush(Color.Parse("#D6D8DC"));
    static readonly IBrush Dark = new SolidColorBrush(Color.Parse("#E0101114"));
    static readonly IBrush InsetBack = new SolidColorBrush(Color.Parse("#F0141518"));
    static readonly IBrush RoadThrough = new SolidColorBrush(Color.Parse("#A0B4B7C0"));
    static readonly IBrush Gravel = new SolidColorBrush(Color.Parse("#8A6844"));
    static readonly IBrush GravelEdge = new SolidColorBrush(Color.Parse("#5E4630"));
    static readonly IBrush GravelThrough = new SolidColorBrush(Color.Parse("#A0C9A27A"));
    static readonly IBrush HoverDot = new SolidColorBrush(Color.Parse("#80FFFFFF"));
    static readonly Typeface Face = new(FontFamily.Default);

    // the camera: its distance in view half-widths, and how far it may tilt from straight down (the eye stays above
    // the ground: past this the ground ahead flattens into a line)
    const double CamHalves = 2.5;
    public const double MaxPitch = 80 * Math.PI / 180;
    // this render's tilt
    double Sin, Cos = 1;

    // the transform of the last render: screen focus (_cx, _cy) shows world (_wx, _wy) at _scale px/m, the world turned
    // so (_hx, _hy) points up, tilted by the pitch and seen from _cam metres away; _tilt: tilted enough to stand things up
    double _cx, _cy, _scale = 1, _wx, _wy;
    bool _tilt;
    double _hx, _hy = -1, _cam = 1;

    // where the view is when moved off the picked call (null = on the call)
    (double X, double Y)? _free;
    int _lastPicked = -2;
    bool _lastWhole;

    bool _dragging, _panning, _scrubbing, _rotating;
    /// <summary>The road's spot under the mouse (a distance), where a double click adds a call.</summary>
    double? _hover;
    (double X, double Y) _grab;
    Point _drag;
    Rect _inset;
    double _isc = 1, _iox, _ioy, _ilo, _ihi;

    static StageMapControl()
    {
        AffectsRender<StageMapControl>(StateProperty);
        FocusableProperty.OverrideDefaultValue<StageMapControl>(true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty)
        {
            if (change.OldValue is PacenoteMapState o) o.Changed -= InvalidateVisual;
            if (change.NewValue is PacenoteMapState n) n.Changed += InvalidateVisual;
        }
    }

    (double Lo, double Hi) CallRange(PacenoteMapState s, StageRoad road)
    {
        if (s.Calls.Count == 0) return (0, road.LengthM);
        return (Math.Max(0, s.Calls[0].DistanceM - 150), Math.Min(road.LengthM, s.Calls[^1].DistanceM + s.Calls[^1].LengthM + 150));
    }

    /// <summary>The road's box between two distances, in axes turned by (cos, sin) (unturned by default).</summary>
    static (double MinX, double MinY, double MaxX, double MaxY) RoadBounds(StageRoad road, double lo, double hi, double hy = -1, double hx = 0)
    {
        // across the camera's up and down the screen: with up = (hx, hy), right is (-hy, hx)
        double a = double.MaxValue, b = double.MaxValue, c = double.MinValue, d = double.MinValue;
        foreach (var p in road.Points)
        {
            if (p[3] < lo || p[3] > hi) continue;
            double u = -p[0] * hy + p[1] * hx, v = -(p[0] * hx + p[1] * hy);
            a = Math.Min(a, u); b = Math.Min(b, v); c = Math.Max(c, u); d = Math.Max(d, v);
        }
        return a > c ? (0, 0, 1, 1) : (a, b, c, d);
    }

    /// <summary>The nearest point of the road (between lo and hi) to a world point: its distance along the road.</summary>
    static double Nearest(StageRoad road, double wx, double wy, double lo, double hi)
    {
        double best = double.MaxValue, at = lo;
        foreach (var q in road.Points)
        {
            if (q[3] < lo || q[3] > hi) continue;
            var d = (q[0] - wx) * (q[0] - wx) + (q[1] - wy) * (q[1] - wy);
            if (d < best) { best = d; at = q[3]; }
        }
        return at;
    }

    // --- projection ---
    /// <summary>How far a world point is from the camera, in camera distances (1 = the focus; always 1 flat).</summary>
    double Depth(double x, double y)
    {
        var ry = (x - _wx) * _hx + (y - _wy) * _hy;
        return 1 + ry * Sin / _cam;
    }

    bool Visible(double x, double y) => Depth(x, y) > 0.25;

    Point ToScreen(double x, double y)
    {
        double dx = x - _wx, dy = y - _wy;
        double rx = -dx * _hy + dy * _hx, ry = dx * _hx + dy * _hy;
        var z = Math.Max(_cam * 0.05, _cam + ry * Sin);
        var f = _scale * _cam;
        return new(_cx + f * rx / z, _cy - f * ry * Cos / z);
    }

    (double X, double Y) ToWorld(Point p)
    {
        var f = _scale * _cam;
        double a = (p.X - _cx) / f, b = (_cy - p.Y) / f;
        var den = Math.Max(0.03, Cos - b * Sin); // above the horizon: as far as it goes
        var ry = b * _cam / den;
        var rx = a * (_cam + ry * Sin);
        return (_wx - rx * _hy + ry * _hx, _wy + rx * _hx + ry * _hy);
    }

    public override void Render(DrawingContext ctx)
    {
        var size = Bounds.Size;
        ctx.FillRectangle(Brushes.Transparent, new Rect(size));
        var s = State;
        if (s?.Road is not { Points.Count: > 1 } road) return;
        var (lo, hi) = CallRange(s, road);
        _hx = Math.Cos(s.Heading); _hy = Math.Sin(s.Heading);
        var picked = s.Picked >= 0 && s.Picked < s.Calls.Count ? s.Calls[s.Picked] : null;

        // a new call picked, or back to the whole stage: the view goes back on the call / the stage
        if (s.Picked != _lastPicked || (s.ViewM == null && !_lastWhole)) _free = null;
        _lastPicked = s.Picked;
        _lastWhole = s.ViewM == null;

        // view: centred on the picked call (or where it was moved to), or the whole stage
        if (s.ViewM is { } half && (picked != null || _free != null))
        {
            if (!_dragging) // the view holds still under the dragged dot
            {
                if (_free is { } f) { _wx = f.X; _wy = f.Y; }
                else
                {
                    var (x, y, _) = road.At(picked!.DistanceM + picked.LengthM / 2);
                    _wx = x; _wy = y;
                }
            }
            var pitch = Math.Clamp(s.Pitch, 0, MaxPitch);
            Sin = pitch < 0.005 ? 0 : Math.Sin(pitch); Cos = Math.Cos(pitch);
            _tilt = pitch > 4 * Math.PI / 180;
            _scale = Math.Min(size.Width, size.Height) / (2 * half);
            // always the same field of view: the camera stays at the same distance whatever the tilt (moving it back
            // as it tilted was a zoom in disguise); near trees fade instead (FadeFrom/FadeTo)
            _cam = CamHalves * half;
            _cx = size.Width / 2;
            _cy = size.Height * (0.5 + 0.2 * pitch / MaxPitch); // tilted, more room for what lies ahead
        }
        else
        {
            // the whole stage, from straight above, turned as the camera is
            _tilt = false; Sin = 0; Cos = 1;
            var b = RoadBounds(road, lo, hi, _hy, _hx); // across, along the camera's up
            _cx = size.Width / 2; _cy = size.Height / 2;
            _cam = 1;
            _scale = Math.Min((size.Width - 60) / Math.Max(1, b.MaxX - b.MinX), (size.Height - 60) / Math.Max(1, b.MaxY - b.MinY));
            if (_free is { } f) { _wx = f.X; _wy = f.Y; }
            else
            {
                double u = (b.MinX + b.MaxX) / 2, v = -(b.MinY + b.MaxY) / 2;
                _wx = -u * _hy + v * _hx; _wy = u * _hx + v * _hy;
            }
        }

        // the scenery's ground, under everything
        TakeScenery(s.SceneryOn ? s.Scenery : null);
        if (_sc != null) using (ctx.PushClip(new Rect(size))) DrawGround(ctx, _sc, size);

        // road: the stage's part solid, the rest of the line faint
        var roadWidth = Math.Clamp(8 * _scale, 3, 26);
        DrawLine(ctx, road, 0, road.LengthM, Faint, Math.Max(2, roadWidth * 0.6));
        TakeRoadKinds(road);
        DrawRoad(ctx, road, lo, hi, k => k == SceneryGround.Gravel ? GravelEdge : RoadEdge, roadWidth + 2);
        DrawRoad(ctx, road, lo, hi, k => k == SceneryGround.Gravel ? Gravel : Road, roadWidth);
        if (_sc != null)
            using (ctx.PushClip(new Rect(size)))
                if (_tilt) DrawObjectsTilted(ctx, _sc, size, s.SceneryShown); else DrawObjectsFlat(ctx, _sc, size, s.SceneryShown);
        // the stage's road through the trees in front of it: seen through, so the route always shows
        if (_sc != null && _tilt) DrawRoad(ctx, road, lo, hi, k => k == SceneryGround.Gravel ? GravelThrough : RoadThrough, roadWidth * 0.55);
        if (picked != null)
            DrawLine(ctx, road, picked.DistanceM, picked.DistanceM + Math.Max(picked.LengthM, 2), Red, roadWidth * 0.75);

        // the spot a double click would add a call at
        if (_hover is { } hv)
        {
            var (x, y, _) = road.At(hv);
            if (Visible(x, y)) ctx.DrawEllipse(HoverDot, null, ToScreen(x, y), 5, 5);
        }

        // calls
        var view = new Rect(size);
        var labels = _scale > 0.25 || s.ViewM != null;
        var placed = new List<Rect>();
        for (var i = 0; i < s.Calls.Count; i++)
        {
            if (i == s.Picked) continue;
            var c = s.Calls[i];
            var (x, y, _) = road.At(c.DistanceM);
            if (!Visible(x, y)) continue;
            var p = ToScreen(x, y);
            if (!view.Inflate(20).Contains(p)) continue;
            var distanceOnly = c.Tokens.Count > 0 && c.Tokens.All(t => s.Category(t) == "Distances");
            var r = distanceOnly ? 3.5 : 5;
            ctx.DrawEllipse(Dark, new Pen(distanceOnly ? Grey : Pink, 2), p, r, r);
            if (!labels || distanceOnly) continue;
            var text = Text($"{i:D4} {string.Join(' ', c.Tokens.Where(t => s.Category(t) != "Pauses").Take(2))}", 11, Label);
            var box = new Rect(p.X + 9, p.Y - text.Height / 2, text.Width, text.Height);
            if (placed.Any(b => b.Intersects(box))) continue;
            placed.Add(box);
            ctx.DrawText(text, box.TopLeft);
        }
        if (picked != null)
        {
            var (x, y, _) = road.At(picked.DistanceM);
            if (Visible(x, y))
            {
                var p = ToScreen(x, y);
                ctx.DrawEllipse(Red, new Pen(Brushes.White, 2), p, 8, 8);
                var text = Text($"{s.Picked:D4} {string.Join(' ', picked.Tokens)}", 13, Brushes.White, FontWeight.SemiBold);
                var box = new Rect(p.X - text.Width / 2 - 8, p.Y - 40, text.Width + 16, text.Height + 8);
                if (box.Y < 4) box = box.WithY(p.Y + 14);
                ctx.FillRectangle(Red, box);
                ctx.DrawText(text, new Point(box.X + 8, box.Y + 4));
            }
        }

        // scale bar (true at the focus)
        var bar = NiceLength(140 / _scale);
        var px = bar * _scale;
        var y0 = size.Height - 18;
        ctx.DrawLine(new Pen(Label, 2), new Point(size.Width - 18 - px, y0), new Point(size.Width - 18, y0));
        var lbl = Text(bar >= 1000 ? $"{bar / 1000:0.#} km" : $"{bar:0} m", 11, Label);
        ctx.DrawText(lbl, new Point(size.Width - 18 - lbl.Width, y0 - lbl.Height - 3));

        DrawInset(ctx, s, road, lo, hi, size);
        DrawSceneryNote(ctx, s);
    }

    void DrawInset(DrawingContext ctx, PacenoteMapState s, StageRoad road, double lo, double hi, Size size)
    {
        if (s.ViewM == null || size.Width < 360) { _inset = default; return; }
        _inset = new Rect(10, size.Height - 130, 150, 120);
        _ilo = lo; _ihi = hi;
        ctx.FillRectangle(InsetBack, _inset);
        ctx.DrawRectangle(new Pen(RoadEdge, 1), _inset);
        var b = RoadBounds(road, lo, hi);
        var sc = Math.Min((_inset.Width - 20) / Math.Max(1, b.MaxX - b.MinX), (_inset.Height - 34) / Math.Max(1, b.MaxY - b.MinY));
        double ox = _inset.X + _inset.Width / 2 - (b.MinX + b.MaxX) / 2 * sc, oy = _inset.Y + (_inset.Height - 14) / 2 - (b.MinY + b.MaxY) / 2 * sc;
        _isc = sc; _iox = ox; _ioy = oy;
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            var first = true;
            foreach (var p in road.Points)
            {
                if (p[3] < lo || p[3] > hi) continue;
                var q = new Point(ox + p[0] * sc, oy + p[1] * sc);
                if (first) { gc.BeginFigure(q, false); first = false; } else gc.LineTo(q);
            }
            if (!first) gc.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Grey, 1.5), g);
        // the main view's area; tilted, a small cone from the camera's spot towards where it looks
        Point In((double X, double Y) w) => new(ox + w.X * sc, oy + w.Y * sc);
        var area = new StreamGeometry();
        using (var gc = area.Open())
        if (_tilt)
        {
            var apex = In((_wx, _wy));
            Point Edge(Point screen)
            {
                var q = In(ToWorld(screen));
                double dx = q.X - apex.X, dy = q.Y - apex.Y, l = Math.Sqrt(dx * dx + dy * dy);
                return l < 0.01 ? apex : new Point(apex.X + dx / l * 16, apex.Y + dy / l * 16);
            }
            gc.BeginFigure(apex, true);
            gc.LineTo(Edge(new Point(0, 0)));
            gc.LineTo(Edge(new Point(size.Width, 0)));
            gc.EndFigure(true);
        }
        else
        {
            gc.BeginFigure(In(ToWorld(new Point(0, 0))), false);
            gc.LineTo(In(ToWorld(new Point(size.Width, 0))));
            gc.LineTo(In(ToWorld(new Point(size.Width, size.Height))));
            gc.LineTo(In(ToWorld(new Point(0, size.Height))));
            gc.EndFigure(true);
        }
        using (ctx.PushClip(_inset))
            ctx.DrawGeometry(_tilt ? new SolidColorBrush(Color.Parse("#66FF0018")) : null, new Pen(Red, _tilt ? 1 : 1.5), area);
        var len = (hi - lo) / 1000.0;
        ctx.DrawText(Text(AcrLauncher.Core.L.F("whole stage · {0:0.0} km", len), 10, Grey), new Point(_inset.X + 8, _inset.Bottom - 16));
    }

    /// <summary>The road between two distances. Tilted, it is drawn in short pieces that get thinner far away.</summary>
    void DrawLine(DrawingContext ctx, StageRoad road, double from, double to, IBrush brush, double width)
    {
        var flatPen = new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var g = new StreamGeometry();
        var gc = g.Open();
        var started = false;
        var n = 0;
        double depth = 1;
        Point last = default;
        void Flush()
        {
            if (!started) return;
            gc.EndFigure(false);
            gc.Dispose();
            ctx.DrawGeometry(null, _tilt ? new Pen(brush, Math.Max(1, width / depth), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round) : flatPen, g);
            g = new StreamGeometry(); gc = g.Open(); started = false; n = 0;
        }
        void Add(double x, double y)
        {
            if (_tilt && !Visible(x, y)) { Flush(); return; }
            var q = ToScreen(x, y);
            if (!started) { gc.BeginFigure(q, false); started = true; last = q; depth = Depth(x, y); return; }
            if (Math.Abs(q.X - last.X) + Math.Abs(q.Y - last.Y) < 0.8) return;
            gc.LineTo(q); last = q; n++;
            if (_tilt && (n >= 6 || Math.Abs(Depth(x, y) - depth) > depth * 0.12))
            {
                Flush();
                gc.BeginFigure(q, false); started = true; last = q; depth = Depth(x, y);
            }
        }
        var (sx, sy, _) = road.At(from);
        Add(sx, sy);
        foreach (var p in road.Points)
            if (p[3] > from && p[3] < to) Add(p[0], p[1]);
        var (ex, ey, _) = road.At(to);
        Add(ex, ey);
        Flush();
        gc.Dispose();
    }

    /// <summary>The road between two distances, each stretch in its surface's colour (<see cref="TakeRoadKinds"/>).</summary>
    void DrawRoad(DrawingContext ctx, StageRoad road, double from, double to, Func<SceneryGround, IBrush> brush, double width)
    {
        if (_roadKinds == null) { DrawLine(ctx, road, from, to, brush(SceneryGround.None), width); return; }
        var pts = road.Points;
        var start = from;
        var kind = SceneryGround.None;
        var first = true;
        for (var i = 0; i < pts.Count; i++)
        {
            var d = pts[i][3];
            if (d < from) continue;
            if (d > to) break;
            if (first) { kind = _roadKinds[i]; first = false; continue; }
            if (_roadKinds[i] == kind) continue;
            DrawLine(ctx, road, start, d, brush(kind), width);
            start = d; kind = _roadKinds[i];
        }
        DrawLine(ctx, road, start, to, brush(kind), width);
    }

    static double NiceLength(double m)
    {
        var steps = new double[] { 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 };
        return steps.LastOrDefault(v => v <= m, 10);
    }

    static FormattedText Text(string s, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Face.FontFamily, FontStyle.Normal, weight), GameFont.Size(size), brush);

    // --- mouse ---
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var s = State;
        if (s?.Road is not { } road) return;
        var p = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed && !_inset.Contains(p))
        {
            // the right button orbits round the middle of the view; from the whole stage, the view stays where it is
            _rotating = true;
            _drag = p;
            if (s.ViewM == null) { _free = (_wx, _wy); _lastWhole = false; s.ViewM = Math.Clamp(Math.Max(Bounds.Width, Bounds.Height) / 2 / _scale, 40, 6000); }
            _free ??= (_wx, _wy);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        if (_inset.Contains(p)) { _scrubbing = true; e.Pointer.Capture(this); JumpTo(road, p); return; }
        if (s.Picked >= 0 && s.Picked < s.Calls.Count)
        {
            var (x, y, _) = road.At(s.Calls[s.Picked].DistanceM);
            if (Visible(x, y) && Distance(ToScreen(x, y), p) < 12) { _dragging = true; e.Pointer.Capture(this); return; }
        }
        var best = -1;
        var bestD = 12.0;
        for (var i = 0; i < s.Calls.Count; i++)
        {
            var (x, y, _) = road.At(s.Calls[i].DistanceM);
            if (!Visible(x, y)) continue;
            var d = Distance(ToScreen(x, y), p);
            if (d < bestD) { bestD = d; best = i; }
        }
        if (best >= 0) { s.PickCall?.Invoke(best); return; }
        // a double click on the road: a new call there
        if (e.ClickCount == 2 && RoadUnder(s, road, p) is { } at)
        {
            _hover = null;
            s.AddAt?.Invoke(at);
            e.Handled = true;
            return;
        }
        // off the calls: drag the map
        _panning = true;
        _grab = ToWorld(p);
        _drag = p;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Pointer.Capture(this);
    }

    /// <summary>The inset was clicked: the view goes to the nearest point of the road there, turned along it.</summary>
    void JumpTo(StageRoad road, Point p)
    {
        var at = Nearest(road, (p.X - _iox) / _isc, (p.Y - _ioy) / _isc, _ilo, _ihi);
        var (x, y, _) = road.At(at);
        _free = (x, y);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var s = State;
        if (s?.Road is not { } road) return;
        var pos = e.GetPosition(this);
        if (_scrubbing) { JumpTo(road, pos); return; }
        if (_rotating)
        {
            // sideways turns, up tilts towards the horizon (never under the ground)
            s.Heading -= (pos.X - _drag.X) * 0.006;
            s.Pitch = Math.Clamp(s.Pitch - (pos.Y - _drag.Y) * 0.005, 0, MaxPitch);
            _drag = pos;
            s.Raise();
            return;
        }
        if (_panning)
        {
            double nx, ny;
            if (_tilt)
            {
                // tilted: move at the focus's scale, so the far rows don't fling the view
                var (sx, sy) = (pos.X - _drag.X, pos.Y - _drag.Y);
                double rx = -sx / _scale, ry = sy / (_scale * Cos);
                nx = _wx - rx * _hy + ry * _hx; ny = _wy + rx * _hx + ry * _hy;
            }
            else
            {
                // keep the grabbed spot under the pointer
                var (cx, cy) = ToWorld(pos);
                nx = _wx + _grab.X - cx; ny = _wy + _grab.Y - cy;
            }
            _drag = pos;
            _free = (nx, ny);
            _wx = _free.Value.X; _wy = _free.Value.Y;
            InvalidateVisual();
            return;
        }
        if (!_dragging)
        {
            var h = _inset.Contains(pos) || NearCall(s, road, pos) ? null : RoadUnder(s, road, pos);
            if (h != _hover) { _hover = h; InvalidateVisual(); }
            return;
        }
        if (s.Picked < 0 || s.Picked >= s.Calls.Count) return;
        // the nearest point of the road between the neighbouring calls
        var lo = s.Picked > 0 ? s.Calls[s.Picked - 1].DistanceM + 0.5 : 0;
        var hi = s.Picked < s.Calls.Count - 1 ? s.Calls[s.Picked + 1].DistanceM - 0.5 : road.LengthM;
        var (wx, wy) = ToWorld(pos);
        s.MovePicked?.Invoke(Nearest(road, wx, wy, lo, hi));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging || _panning || _scrubbing || _rotating)
        {
            _dragging = _panning = _scrubbing = _rotating = false;
            Cursor = null;
            e.Pointer.Capture(null);
        }
    }

    /// <summary>The pointer was taken away in mid-drag (another window came up): no release follows, the drag ends here.</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_dragging && !_panning && !_scrubbing && !_rotating) return;
        _dragging = _panning = _scrubbing = _rotating = false;
        Cursor = null;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != null) { _hover = null; InvalidateVisual(); }
    }

    bool NearCall(PacenoteMapState s, StageRoad road, Point p)
    {
        foreach (var c in s.Calls)
        {
            var (x, y, _) = road.At(c.DistanceM);
            if (Visible(x, y) && Distance(ToScreen(x, y), p) < 12) return true;
        }
        return false;
    }

    /// <summary>The stage's road under a screen point (within a few pixels): its distance there, or null.</summary>
    double? RoadUnder(PacenoteMapState s, StageRoad road, Point p)
    {
        var (lo, hi) = CallRange(s, road);
        var (wx, wy) = ToWorld(p);
        double best = double.MaxValue, at = -1;
        var pts = road.Points;
        for (var i = 0; i + 1 < pts.Count; i++)
        {
            var a = pts[i]; var b = pts[i + 1];
            if (b[3] < lo || a[3] > hi) continue;
            double dx = b[0] - a[0], dy = b[1] - a[1], len2 = dx * dx + dy * dy;
            var t = len2 < 1e-6 ? 0 : Math.Clamp(((wx - a[0]) * dx + (wy - a[1]) * dy) / len2, 0, 1);
            double px = a[0] + dx * t - wx, py = a[1] + dy * t - wy, d2 = px * px + py * py;
            if (d2 < best) { best = d2; at = Math.Clamp(a[3] + (b[3] - a[3]) * t, lo, hi); }
        }
        if (at < 0) return null;
        var (x, y, _) = road.At(at);
        if (!Visible(x, y)) return null;
        var reach = Math.Max(8, Math.Clamp(8 * _scale, 3, 26) / Depth(x, y) / 2 + 3);
        return Distance(ToScreen(x, y), p) <= reach ? at : null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var s = State;
        if (s == null) return;
        if (s.ViewM == null) { _free = (_wx, _wy); _lastWhole = false; } // zooming in from the whole stage keeps its middle
        var v = s.ViewM ?? Math.Max(Bounds.Width, Bounds.Height) / 2 / _scale;
        s.ViewM = Math.Clamp(e.Delta.Y > 0 ? v / 1.25 : v * 1.25, 40, 6000);
        s.Raise();
        e.Handled = true;
    }

    static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
