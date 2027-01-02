using AcrLauncher.Content;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AcrLauncher.App;

/// <summary>
/// The stage map's scenery (<see cref="PacenoteMapState.Scenery"/>): the ground from above as pictures, then the trees,
/// buildings, fences and cars, flat from above or, with the road ahead, standing up in the tilted view. A tree whose crown
/// is over the road is drawn faint, so the road and its calls stay readable.
/// </summary>
public sealed partial class StageMapControl
{
    static readonly IBrush[] Fill =
    [
        new SolidColorBrush(Color.FromRgb(30, 64, 44)),    // conifer
        new SolidColorBrush(Color.FromRgb(74, 100, 48)),   // tree
        new SolidColorBrush(Color.FromRgb(70, 88, 52)),    // bush
        new SolidColorBrush(Color.FromRgb(196, 120, 84)),  // building
        new SolidColorBrush(Color.FromRgb(176, 170, 150)), // fence
        new SolidColorBrush(Color.FromRgb(150, 176, 206)), // car
        new SolidColorBrush(Color.FromRgb(120, 122, 128)), // anything else big
        new SolidColorBrush(Color.FromRgb(226, 196, 112)), // chicane bale
        new SolidColorBrush(Color.FromRgb(245, 168, 50)),  // gantry
    ];
    static readonly IBrush[] Faded = Fill.Select(b => (IBrush)new SolidColorBrush(((SolidColorBrush)b).Color, 0.28)).ToArray();
    static readonly IBrush[] Wall = Fill.Select(b => { var c = ((SolidColorBrush)b).Color; return (IBrush)new SolidColorBrush(Color.FromRgb((byte)(c.R * 0.62), (byte)(c.G * 0.62), (byte)(c.B * 0.62))); }).ToArray();
    static readonly IPen Trunk = new Pen(new SolidColorBrush(Color.FromRgb(58, 48, 38)), 1.2);
    static readonly IBrush NoteBack = new SolidColorBrush(Color.Parse("#C0101114"));

    // ground colours, lit by the pixel's shade
    static readonly (byte R, byte G, byte B)[] GroundRgb =
        [(0, 0, 0), (54, 64, 46), (92, 84, 66), (138, 104, 68), (78, 80, 86), (196, 200, 210), (44, 66, 96)];

    StageScenery? _sc;
    readonly Dictionary<(int L, int X, int Y), Bitmap?> _tiles = [];
    /// <summary>The objects of each 64 m square: (first, count), as the scenery keeps them in order.</summary>
    readonly Dictionary<(int, int), (int From, int Count)> _squares = [];

    void TakeScenery(StageScenery? sc)
    {
        if (ReferenceEquals(sc, _sc)) return;
        _sc = sc;
        foreach (var b in _tiles.Values) b?.Dispose();
        _tiles.Clear();
        _squares.Clear();
        if (sc == null) return;
        for (var i = 0; i < sc.Objects.Length;)
        {
            var k = Square(sc.Objects[i].X, sc.Objects[i].Y);
            var j = i;
            while (j < sc.Objects.Length && Square(sc.Objects[j].X, sc.Objects[j].Y) == k) j++;
            _squares.TryAdd(k, (i, j - i));
            i = j;
        }
    }

    /// <summary>The surface under each point of the road, from the scenery's ground (gravel shows brown); null without one.</summary>
    SceneryGround[]? _roadKinds;
    (StageScenery? Sc, StageRoad? Road) _kindsFor;

    void TakeRoadKinds(StageRoad road)
    {
        var sc = State?.Scenery;
        if (_kindsFor == (sc, road)) return;
        _kindsFor = (sc, road);
        _roadKinds = null;
        if (sc == null) return;
        var kinds = road.Points.Select(p => sc.RoadAt(p[0], p[1])).ToArray();
        if (kinds.All(k => k == SceneryGround.None)) return;
        // a gap (a bridge, a spot the ground missed) takes the surface around it
        for (var i = 1; i < kinds.Length; i++) if (kinds[i] == SceneryGround.None) kinds[i] = kinds[i - 1];
        for (var i = kinds.Length - 2; i >= 0; i--) if (kinds[i] == SceneryGround.None) kinds[i] = kinds[i + 1];
        // no flicker: a stretch shorter than 15 m takes the surface before it
        var pts = road.Points;
        for (var i = 1; i < kinds.Length; i++)
        {
            if (kinds[i] == kinds[i - 1]) continue;
            var j = i;
            while (j < kinds.Length && kinds[j] == kinds[i]) j++;
            if (j < kinds.Length && pts[j][3] - pts[i][3] < 15) for (var k = i; k < j; k++) kinds[k] = kinds[i - 1];
        }
        _roadKinds = kinds;
    }

    static (int, int) Square(double x, double y) => ((int)Math.Floor(x / 64), (int)Math.Floor(y / 64));

    Bitmap? Tile(StageScenery sc, int level, int x, int y)
    {
        if (_tiles.TryGetValue((level, x, y), out var b)) return b;
        if (_tiles.Count > 400) { foreach (var old in _tiles.Values) old?.Dispose(); _tiles.Clear(); }
        var px = sc.Pixels(level, x, y);
        if (px != null)
        {
            var n = StageScenery.TilePx;
            var wb = new WriteableBitmap(new PixelSize(n, n), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                var row = new byte[n * 4];
                for (var yy = 0; yy < n; yy++)
                {
                    for (var xx = 0; xx < n; xx++)
                    {
                        var (g, shade) = StageScenery.Of(px[yy * n + xx]);
                        var o = xx * 4;
                        if (g == SceneryGround.None) { row[o] = row[o + 1] = row[o + 2] = row[o + 3] = 0; continue; }
                        var (r, gg, bb) = GroundRgb[(int)g];
                        row[o] = (byte)Math.Min(255, bb * shade); row[o + 1] = (byte)Math.Min(255, gg * shade); row[o + 2] = (byte)Math.Min(255, r * shade); row[o + 3] = 255;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + yy * fb.RowBytes, row.Length);
                }
            }
            b = wb;
        }
        _tiles[(level, x, y)] = b;
        return b;
    }

    /// <summary>World (metres) → screen, for a picture whose pixel (0, 0) is at (x0, y0) and m metres wide: flat a turn and
    /// a scale, tilted a perspective.</summary>
    Matrix PictureToScreen(double x0, double y0, double m)
    {
        double ex = x0 - _wx, ey = y0 - _wy;
        var f = _scale * _cam;
        double rxu = -m * _hy, ryu = m * _hx, rxv = m * _hx, ryv = m * _hy;
        double rxc = -ex * _hy + ey * _hx, ryc = ex * _hx + ey * _hy;
        double zu = Sin * ryu, zv = Sin * ryv, zc = Sin * ryc + _cam;
        return new Matrix(_cx * zu + f * rxu, _cy * zu - f * Cos * ryu, zu,
                          _cx * zv + f * rxv, _cy * zv - f * Cos * ryv, zv,
                          _cx * zc + f * rxc, _cy * zc - f * Cos * ryc, zc);
    }

    // tilted: the ground is drawn between these depths (in camera distances)
    const double NearDepth = 0.3, FarDepth = 9;

    void DrawGround(DrawingContext ctx, StageScenery sc, Size size)
    {
        var n = StageScenery.TilePx;
        // what the screen sees of the world, as a box
        var corners = new[] { new Point(0, 0), new Point(size.Width, 0), new Point(size.Width, size.Height), new Point(0, size.Height) }.Select(ToWorld).ToList();
        if (Sin > 0)
        {
            // as far as the far depth goes, and round the camera
            var reach = (FarDepth - 1) * _cam / Sin;
            corners.Add((_wx + _hx * reach - _hy * reach * 1.5, _wy + _hy * reach + _hx * reach * 1.5));
            corners.Add((_wx + _hx * reach + _hy * reach * 1.5, _wy + _hy * reach - _hx * reach * 1.5));
            corners.Add((_wx - _hx * _cam, _wy - _hy * _cam));
        }
        double minX = corners.Min(c => c.X), maxX = corners.Max(c => c.X), minY = corners.Min(c => c.Y), maxY = corners.Max(c => c.Y);
        // the overview far out, else the corridor, the finest near the road when its pixels show
        var wide = _scale * StageScenery.MPerPx[1] < 0.3;
        var levels = wide ? new[] { 2 } : _scale * StageScenery.MPerPx[0] > 0.7 ? new[] { 1, 0 } : new[] { 1 };
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality, EdgeMode = EdgeMode.Aliased } /* soft tile edges show as seams */))
            foreach (var level in levels)
            {
                var m = StageScenery.MPerPx[level];
                var tm = n * m;
                foreach (var (tx, ty) in sc.Tiles[level].Keys)
                {
                    double x0 = tx * tm, y0 = ty * tm;
                    if (x0 > maxX || x0 + tm < minX || y0 > maxY || y0 + tm < minY) continue;
                    if (level == 0 && Sin > 0 && _scale / Depth(x0 + tm / 2, y0 + tm / 2) * m < 0.5) continue; // far: the coarser one is enough
                    if (Tile(sc, level, tx, ty) is not { } bmp) continue;
                    DrawPicture(ctx, bmp, x0, y0, m);
                }
            }
    }

    void DrawPicture(DrawingContext ctx, Bitmap bmp, double x0, double y0, double m)
    {
        var n = StageScenery.TilePx;
        var dest = new Rect(0, 0, n + 0.5, n + 0.5); // a hair over, so no seam shows between pictures
        if (Sin == 0)
        {
            using (ctx.PushTransform(PictureToScreen(x0, y0, m))) ctx.DrawImage(bmp, new Rect(0, 0, n, n), dest);
            return;
        }
        // tilted: only the part between the near and far depths (behind the camera a perspective turns over)
        double d00 = Depth(x0, y0), du = (Depth(x0 + m, y0) - d00), dv = (Depth(x0, y0 + m) - d00);
        var corner = new[] { d00, d00 + du * n, d00 + du * n + dv * n, d00 + dv * n };
        if (corner.All(d => d < NearDepth) || corner.All(d => d > FarDepth)) return;
        var pts = new List<Point>();
        Point[] square = [new(0, 0), new(n, 0), new(n, n), new(0, n)];
        double D(Point p) => d00 + du * p.X + dv * p.Y;
        // the square cut by both depth lines
        IEnumerable<Point> Cut(IReadOnlyList<Point> poly, Func<Point, double> keep)
        {
            for (var i = 0; i < poly.Count; i++)
            {
                Point a = poly[i], b = poly[(i + 1) % poly.Count];
                double ka = keep(a), kb = keep(b);
                if (ka >= 0) yield return a;
                if ((ka >= 0) != (kb >= 0)) { var t = ka / (ka - kb); yield return new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }
            }
        }
        var poly = Cut(Cut(square, p => D(p) - NearDepth).ToList(), p => FarDepth - D(p)).ToList();
        if (poly.Count < 3) return;
        var clip = new StreamGeometry();
        using (var gc = clip.Open())
        {
            gc.BeginFigure(poly[0], true);
            foreach (var p in poly.Skip(1)) gc.LineTo(p);
            gc.EndFigure(true);
        }
        using (ctx.PushTransform(PictureToScreen(x0, y0, m)))
        using (ctx.PushGeometryClip(clip))
            ctx.DrawImage(bmp, new Rect(0, 0, n, n), dest);
    }

    /// <summary>The objects in the view, a variant's own only.</summary>
    IEnumerable<SceneryObject> InView(StageScenery sc, double minX, double minY, double maxX, double maxY, bool[]? shown)
    {
        var (a, b) = Square(minX, minY);
        var (c, d) = Square(maxX, maxY);
        if ((long)(c - a + 1) * (d - b + 1) > _squares.Count * 2L)
        {
            foreach (var o in sc.Objects) if (Shown(o) && o.X >= minX && o.X <= maxX && o.Y >= minY && o.Y <= maxY) yield return o;
            yield break;
        }
        for (var x = a; x <= c; x++)
            for (var y = b; y <= d; y++)
                if (_squares.TryGetValue((x, y), out var r))
                    for (var i = r.From; i < r.From + r.Count; i++)
                        if (Shown(sc.Objects[i])) yield return sc.Objects[i];
        bool Shown(SceneryObject o) => shown == null || o.Layers >= shown.Length || shown[o.Layers];
    }

    void DrawObjectsFlat(DrawingContext ctx, StageScenery sc, Size size, bool[]? shown)
    {
        var corners = new[] { new Point(0, 0), new Point(size.Width, 0), new Point(size.Width, size.Height), new Point(0, size.Height) }.Select(ToWorld).ToList();
        double pad = 30;
        foreach (var o in InView(sc, corners.Min(c => c.X) - pad, corners.Min(c => c.Y) - pad, corners.Max(c => c.X) + pad, corners.Max(c => c.Y) + pad, shown))
        {
            var k = (int)o.Kind;
            var plant = o.Kind is SceneryKind.Conifer or SceneryKind.Tree or SceneryKind.Bush;
            var big = Math.Max(o.HalfX, o.HalfY) * _scale;
            if (big < (plant ? 0.8 : o.Kind is SceneryKind.Bale or SceneryKind.Gantry ? 0.15 : 0.5)) continue;
            var p = ToScreen(o.X, o.Y);
            if (p.X < -big || p.Y < -big || p.X > size.Width + big || p.Y > size.Height + big) continue;
            var brush = o.OverRoad ? Faded[k] : Fill[k];
            if (plant) { ctx.DrawEllipse(brush, null, p, o.HalfX * _scale, o.HalfX * _scale); continue; }
            // a box turned by its yaw and the map's turn
            var g = Box(o, (x, y) => ToScreen(x, y));
            ctx.DrawGeometry(brush, o.Kind switch
            {
                SceneryKind.Fence => new Pen(brush, Math.Max(1, 0.3 * _scale)),
                SceneryKind.Bale or SceneryKind.Gantry => new Pen(brush, 1.5), // seen even zoomed out
                _ => null,
            }, g);
        }
    }

    static StreamGeometry Box(SceneryObject o, Func<double, double, Point> at)
    {
        double c = Math.Cos(o.Yaw), s = Math.Sin(o.Yaw);
        var g = new StreamGeometry();
        using var gc = g.Open();
        Point P(double u, double v) => at(o.X + u * c - v * s, o.Y + u * s + v * c);
        gc.BeginFigure(P(-o.HalfX, -o.HalfY), true);
        gc.LineTo(P(o.HalfX, -o.HalfY)); gc.LineTo(P(o.HalfX, o.HalfY)); gc.LineTo(P(-o.HalfX, o.HalfY));
        gc.EndFigure(true);
        return g;
    }

    /// <summary>Tilted: each object standing up, the far ones first.</summary>
    // objects nearer the camera than FadeTo (in camera distances) fade out, gone at FadeFrom
    const double FadeFrom = 0.55, FadeTo = 0.85;

    void DrawObjectsTilted(DrawingContext ctx, StageScenery sc, Size size, bool[]? shown)
    {
        var reach = (FarDepth - 1) * _cam / Sin;
        double minX = Math.Min(_wx - _hx * _cam, _wx + _hx * reach) - reach, maxX = Math.Max(_wx - _hx * _cam, _wx + _hx * reach) + reach;
        double minY = Math.Min(_wy - _hy * _cam, _wy + _hy * reach) - reach, maxY = Math.Max(_wy - _hy * _cam, _wy + _hy * reach) + reach;
        var list = new List<(double Depth, SceneryObject O, Point P)>();
        foreach (var o in InView(sc, minX, minY, maxX, maxY, shown))
        {
            var d = Depth(o.X, o.Y);
            if (d < FadeFrom || d > FarDepth) continue;
            var s = _scale / d;
            if (Math.Max(o.Height, Math.Max(o.HalfX, o.HalfY)) * s < (o.Kind is SceneryKind.Bale or SceneryKind.Gantry ? 0.4 : 1.2)) continue;
            var p = ToScreen(o.X, o.Y);
            var tall = o.Height * s * Sin;
            if (p.X < -60 - o.HalfX * s || p.X > size.Width + 60 + o.HalfX * s || p.Y < -10 || p.Y - tall > size.Height + 10) continue;
            list.Add((d, o, p));
        }
        list.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        foreach (var (d, o, p) in list)
        {
            // close to the camera, things fade out instead of towering over the view
            using var _ = d < FadeTo ? ctx.PushOpacity((d - FadeFrom) / (FadeTo - FadeFrom)) : default(DrawingContext.PushedState?);
            var s = _scale / d;
            var k = (int)o.Kind;
            var brush = o.OverRoad ? Faded[k] : Fill[k];
            var up = o.Height * s * Sin;
            switch (o.Kind)
            {
                case SceneryKind.Conifer:
                {
                    var w = Math.Max(1, o.HalfX * s);
                    var g = new StreamGeometry();
                    using (var gc = g.Open())
                    {
                        gc.BeginFigure(new Point(p.X - w, p.Y - up * 0.12), true);
                        gc.LineTo(new Point(p.X, p.Y - up)); gc.LineTo(new Point(p.X + w, p.Y - up * 0.12));
                        gc.EndFigure(true);
                    }
                    if (!o.OverRoad) ctx.DrawLine(Trunk, p, new Point(p.X, p.Y - up * 0.15));
                    ctx.DrawGeometry(brush, null, g);
                    break;
                }
                case SceneryKind.Tree or SceneryKind.Bush:
                {
                    var rx = Math.Max(1, o.HalfX * s);
                    var ry = Math.Max(1, Math.Min(o.HalfX * s, up * 0.42));
                    if (!o.OverRoad && o.Kind == SceneryKind.Tree) ctx.DrawLine(Trunk, p, new Point(p.X, p.Y - up + ry));
                    ctx.DrawEllipse(brush, null, new Point(p.X, p.Y - up + ry), rx, ry);
                    break;
                }
                case SceneryKind.Gantry:
                {
                    // its part up in the air, and a post down from each end of it
                    double c = Math.Cos(o.Yaw), sn = Math.Sin(o.Yaw);
                    var along = o.HalfX >= o.HalfY ? (c, sn, (double)o.HalfX) : (-sn, c, (double)o.HalfY);
                    (double X, double Y) a = (o.X - along.Item1 * along.Item3, o.Y - along.Item2 * along.Item3), b = (o.X + along.Item1 * along.Item3, o.Y + along.Item2 * along.Item3);
                    if (Depth(a.X, a.Y) < NearDepth || Depth(b.X, b.Y) < NearDepth) break;
                    Point Up((double X, double Y) w) { var q = ToScreen(w.X, w.Y); return new Point(q.X, q.Y - o.Height * _scale / Depth(w.X, w.Y) * Sin); }
                    var pen = new Pen(brush, Math.Max(1.5, 0.5 * s));
                    ctx.DrawLine(pen, ToScreen(a.X, a.Y), Up(a));
                    ctx.DrawLine(pen, ToScreen(b.X, b.Y), Up(b));
                    ctx.DrawLine(new Pen(brush, Math.Max(2, 0.9 * s)), Up(a), Up(b));
                    break;
                }
                default:
                {
                    // a box: its walls, the far ones first, then its top
                    double c = Math.Cos(o.Yaw), sn = Math.Sin(o.Yaw);
                    var base_ = new (double X, double Y)[4];
                    (double U, double V)[] at = [(-o.HalfX, -o.HalfY), (o.HalfX, -o.HalfY), (o.HalfX, o.HalfY), (-o.HalfX, o.HalfY)];
                    for (var i = 0; i < 4; i++) base_[i] = (o.X + at[i].U * c - at[i].V * sn, o.Y + at[i].U * sn + at[i].V * c);
                    if (base_.Any(b => Depth(b.X, b.Y) < NearDepth)) break;
                    var bot = base_.Select(b => ToScreen(b.X, b.Y)).ToArray();
                    var top = base_.Select((b, i) => new Point(bot[i].X, bot[i].Y - o.Height * _scale / Depth(b.X, b.Y) * Sin)).ToArray();
                    var walls = Enumerable.Range(0, 4).OrderByDescending(i => Depth((base_[i].X + base_[(i + 1) % 4].X) / 2, (base_[i].Y + base_[(i + 1) % 4].Y) / 2));
                    var wall = o.OverRoad ? Faded[k] : Wall[k];
                    foreach (var i in walls)
                    {
                        var j = (i + 1) % 4;
                        var g = new StreamGeometry();
                        using (var gc = g.Open()) { gc.BeginFigure(bot[i], true); gc.LineTo(bot[j]); gc.LineTo(top[j]); gc.LineTo(top[i]); gc.EndFigure(true); }
                        ctx.DrawGeometry(wall, null, g);
                    }
                    var roof = new StreamGeometry();
                    using (var gc = roof.Open()) { gc.BeginFigure(top[0], true); gc.LineTo(top[1]); gc.LineTo(top[2]); gc.LineTo(top[3]); gc.EndFigure(true); }
                    ctx.DrawGeometry(brush, null, roof);
                    break;
                }
            }
        }
    }

    void DrawSceneryNote(DrawingContext ctx, PacenoteMapState s)
    {
        if (s.SceneryNote.Length == 0) return;
        var t = Text(s.SceneryNote, 11, Label);
        var box = new Rect(10, 10, t.Width + 16, t.Height + 8);
        ctx.FillRectangle(NoteBack, box);
        ctx.DrawText(t, new Point(18, 14));
    }
}
