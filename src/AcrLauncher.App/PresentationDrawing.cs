using System.Buffers.Binary;
using System.IO.Compression;
using AcrLauncher.Core;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>A picture as plain pixels (blue, green, red, opacity; not multiplied), for checks and for drawing on.</summary>
sealed class Pixels(int w, int h, byte[] data)
{
    public int W => w;
    public int H => h;
    public byte[] Data => data;

    public static Pixels Of(Bitmap b)
    {
        var size = b.PixelSize;
        using var wb = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var f = wb.Lock();
        b.CopyPixels(f, AlphaFormat.Unpremul);
        var data = new byte[size.Width * size.Height * 4];
        for (var y = 0; y < size.Height; y++) System.Runtime.InteropServices.Marshal.Copy(f.Address + y * f.RowBytes, data, y * size.Width * 4, size.Width * 4);
        return new Pixels(size.Width, size.Height, data);
    }

    public Bitmap ToBitmap()
    {
        var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var f = wb.Lock();
        for (var y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(data, y * w * 4, f.Address + y * f.RowBytes, w * 4);
        return wb;
    }
}

/// <summary>The pictures the launcher draws itself for a mod presentation: route maps and height graphs in the game's
/// style, and each part of the kit shown where the game puts it.</summary>
static class PresentationDrawing
{
    // immutable: this class is first used from a background thread as often as not
    static readonly IBrush Red = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(220, 26, 22));

    /// <summary>Frees a picture that was replaced on screen, once the window shows the new one.</summary>
    public static void Drop(Bitmap? old, Bitmap? now)
    {
        if (old != null && !ReferenceEquals(old, now)) Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
    }

    static RenderTargetBitmap Draw(int w, int h, Action<DrawingContext> draw)
    {
        var b = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
        using var c = b.CreateDrawingContext();
        using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality })) draw(c);
        return b;
    }

    static void Line(DrawingContext c, IReadOnlyList<(double X, double Y)> pts, double width, IBrush brush)
    {
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(pts[0].X, pts[0].Y), false);
            foreach (var p in pts.Skip(1)) s.LineTo(new Point(p.X, p.Y));
            s.EndFigure(false);
        }
        c.DrawGeometry(null, new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
    }

    /// <summary>All the roads, white: the stage's base map.</summary>
    public static Bitmap BaseMap(PresentationProject p)
    {
        var f = StageDrawing.Frame(p.Roads);
        return Draw(StageDrawing.MapSize, StageDrawing.MapSize, c => { foreach (var r in p.Roads) Line(c, Px(r, f), StageDrawing.RoadPx, Brushes.White); });
    }

    static List<(double X, double Y)> Px(StageRoadLine r, (double K, double X, double Y) f) =>
        Enumerable.Range(0, r.Count).Select(r.At).Select(p => (p.X * f.K + f.X, p.Y * f.K + f.Y)).ToList();

    /// <summary>A variant's map: the driven part in red over the base map, with its start, finish and direction.</summary>
    public static Bitmap VariantMap(PresentationProject p, VariantRoute r)
    {
        const int n = StageDrawing.MapSize;
        var f = StageDrawing.Frame(p.Roads);
        var roads = p.Roads.Select(x => Px(x, f)).ToList();
        var part = r.X.Select((x, i) => (X: x * f.K + f.X, Y: r.Y[i] * f.K + f.Y)).ToList();
        var ahead = StageDrawing.Ahead(part, r.S);
        var m = StageDrawing.MarksOf(part, roads.SelectMany(x => x).ToList(), ahead);

        // the white road is cut out under the red one: no white rim shows around it
        using var white = BaseMap(p);
        using var cut = Draw(n, n, c => Line(c, part, StageDrawing.RoadPx + 3, Brushes.Black));
        var (under, mask) = (Pixels.Of(white), Pixels.Of(cut));
        for (var k = 3; k < under.Data.Length; k += 4) under.Data[k] = (byte)(under.Data[k] * (255 - mask.Data[k]) / 255);
        using var rest = under.ToBitmap();
        return Draw(n, n, c =>
        {
            c.DrawImage(rest, new Rect(0, 0, n, n));
            Line(c, part, StageDrawing.RoadPx, Red);
            using (c.PushTransform(Matrix.CreateRotation(m.ArrowAngle) * Matrix.CreateTranslation(m.Arrow.X, m.Arrow.Y)))
            {
                var g = new StreamGeometry();
                using (var s = g.Open())
                {
                    s.BeginFigure(new Point(22, 0), true);
                    s.LineTo(new Point(-17, -16)); s.LineTo(new Point(-7, 0)); s.LineTo(new Point(-17, 16));
                    s.EndFigure(true);
                }
                c.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 2), g);
            }
            void Disc((double X, double Y) at, IBrush rim, IBrush fill)
            {
                c.DrawEllipse(rim, null, new Point(at.X, at.Y), 13, 13);
                c.DrawEllipse(fill, null, new Point(at.X, at.Y), 10, 10);
            }
            Disc(m.Start, Red, Brushes.White);
            Disc(m.Finish, Brushes.White, Red);
            var flag = new Rect(m.Flag.X - 20, m.Flag.Y - 15, 40, 30);
            using (c.PushClip(new RoundedRect(flag, 4)))
                for (var y = 0; y < 3; y++)
                    for (var x = 0; x < 4; x++) c.FillRectangle((x + y) % 2 == 1 ? Brushes.Black : Brushes.White, new Rect(flag.X + 10 * x, flag.Y + 10 * y, 10, 10));
        });
    }

    /// <summary>A variant's height graph, with the game's three dashed lines and base line.</summary>
    public static Bitmap Graph(VariantRoute r)
    {
        const int w = StageDrawing.GraphWidth, h = StageDrawing.GraphHeight;
        var line = StageDrawing.Profile(r);
        return Draw(w, h, c =>
        {
            foreach (var (y, step) in new[] { (0.625, 10.125), (66.625, 9.875), (128.625, 10.125) })
                for (var x = -2.5; x < w; x += step) c.FillRectangle(Brushes.White, new Rect(new Point(Math.Max(x, 0), y), new Point(Math.Min(x + 5, w), y + 1.375)));
            c.FillRectangle(Brushes.White, new Rect(0, 139.625, w, 1.375));
            Line(c, line, StageDrawing.ProfilePx, Red);
        });
    }

    // --- pictures of the kit ---

    public static Bitmap Resize(Bitmap b, int w, int h) => Draw(w, h, c => c.DrawImage(b, new Rect(b.Size), new Rect(0, 0, w, h)));

    /// <summary>The middle of a picture, cut to another shape and shrunk.</summary>
    public static Bitmap Crop(Bitmap b, int w, int h)
    {
        var k = Math.Min(b.Size.Width / w, b.Size.Height / h);
        var from = new Rect((b.Size.Width - w * k) / 2, (b.Size.Height - h * k) / 2, w * k, h * k);
        return Draw(w, h, c => c.DrawImage(b, from, new Rect(0, 0, w, h)));
    }

    /// <summary>What a rally plate is made of: the plate without its shadow, where it sits in its picture, and the two
    /// colours that make it up: the lighter one, and the one the game paints the sides of a gantry with.</summary>
    public sealed record PlateLook(Pixels Clean, Rect Box, Color Main, Color Light);

    static Avalonia.Media.Immutable.ImmutableSolidColorBrush Flat(Color c) => new(c);
    static Avalonia.Media.Immutable.ImmutablePen Stroke(Color c, double w) => new(Flat(c), w);

    public static PlateLook LookAt(Bitmap plate)
    {
        var px = Pixels.Of(plate);
        var d = px.Data;
        int x0 = px.W, y0 = px.H, x1 = -1, y1 = -1;
        var bins = new Dictionary<int, (int N, int R, int G, int B)>();
        for (var y = 0; y < px.H; y++)
            for (var x = 0; x < px.W; x++)
            {
                var i = (y * px.W + x) * 4;
                if (d[i + 3] >= 200)
                {
                    (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
                    var key = d[i + 2] / 24 * 121 + d[i + 1] / 24 * 11 + d[i] / 24;
                    var o = bins.GetValueOrDefault(key);
                    bins[key] = (o.N + 1, o.R + d[i + 2], o.G + d[i + 1], o.B + d[i]);
                }
                // the shadow is never more than two thirds opaque; the plate's own smooth edge is kept
                d[i + 3] = (byte)(Math.Max(d[i + 3] - 170, 0) * 3);
            }
        if (x1 < 0) throw new InvalidDataException(L.T("The rally plate is empty."));
        var colours = bins.Values.OrderByDescending(v => v.N).Select(v => Color.FromRgb((byte)(v.R / v.N), (byte)(v.G / v.N), (byte)(v.B / v.N))).ToList();
        static double Far(Color p, Color q) => Math.Sqrt((p.R - q.R) * (p.R - q.R) + (p.G - q.G) * (p.G - q.G) + (p.B - q.B) * (p.B - q.B));
        static double Bright(Color c) => 0.3 * c.R + 0.59 * c.G + 0.11 * c.B;
        var first = colours[0];
        var second = colours.Where(c => Far(c, first) > 110).Cast<Color?>().FirstOrDefault() ?? (Bright(first) > 128 ? Color.FromRgb(40, 44, 52) : Color.FromRgb(233, 233, 233));
        var (main, light) = Bright(first) > Bright(second) ? (second, first) : (first, second);
        return new PlateLook(px, new Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1), main, light);
    }

    /// <summary>The round sticker: the plate without its shadow, as large as it fits, like the game's.</summary>
    public static Bitmap RoundSticker(Bitmap plate, int w, int h)
    {
        var look = LookAt(plate);
        using var clean = look.Clean.ToBitmap();
        var k = Math.Min(w / look.Box.Width, h / look.Box.Height);
        var to = new Rect((w - look.Box.Width * k) / 2, (h - look.Box.Height * k) / 2, look.Box.Width * k, look.Box.Height * k);
        return Draw(w, h, c => c.DrawImage(clean, look.Box, to));
    }

    /// <summary>The wide sticker the way the game's are: the rally's name on the plate's main colour, a thin line around.
    /// "RALLY" stands small above the rest of the name.</summary>
    public static Bitmap NameSticker(Bitmap plate, int w, int h, string name, bool swap)
    {
        var look = LookAt(plate);
        var (back, front) = swap ? (look.Light, look.Main) : (look.Main, look.Light);
        var brush = Flat(front);
        name = name.Trim().ToUpperInvariant();
        bool first = name.StartsWith("RALLY ", StringComparison.Ordinal), last = name.EndsWith(" RALLY", StringComparison.Ordinal);
        var big = first ? name[6..].Trim() : last ? name[..^6].Trim() : name;
        return Draw(w, h, c =>
        {
            c.FillRectangle(Flat(back), new Rect(0, 0, w, h));
            c.DrawRectangle(null, Stroke(front, 6), new Rect(9, 9, w - 18, h - 18));
            double left = 46, room = w - 2 * left, size = first || last ? 108 : 130;
            var t = Text(big, size, brush);
            if (t.Width > room) t = Text(big, size * room / t.Width, brush);
            if (!first && !last) { c.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2)); return; }
            var s = Text("RALLY", 62, brush);
            var top = (h - s.Height * 0.86 - t.Height) / 2;
            c.DrawText(s, new Point(left, top));
            c.DrawText(t, new Point(left, top + s.Height * 0.86));
        });
    }

    /// <summary>The wide sticker cut out of the plate itself: its middle band, under the round top.</summary>
    public static Bitmap BandSticker(Bitmap plate, int w, int h)
    {
        var look = LookAt(plate);
        using var clean = look.Clean.ToBitmap();
        // inside the plate's line and its rounded corners
        var edge = look.Box.Width * 0.022;
        double bw = look.Box.Width - 2 * edge, bh = bw * (h - 22) / (w - 22);
        var from = new Rect(look.Box.X + edge, look.Box.Bottom - look.Box.Width * 0.013 - bh, bw, bh);
        return Draw(w, h, c =>
        {
            c.FillRectangle(Flat(look.Main), new Rect(0, 0, w, h));
            c.DrawImage(clean, from, new Rect(11, 11, w - 22, h - 22)); // up to the line, like the game's: the edge outside it stays one flat colour
            c.DrawRectangle(null, Stroke(look.Light, 6), new Rect(9, 9, w - 18, h - 18));
        });
    }

    /// <summary>A gantry in the layout all the game's share: two colours of the plate in fixed bands (gantry_colours.png:
    /// red = fabric, green = second colour), and the plate on its sign, lying on its side. The blank template gives the folds.</summary>
    public static Pixels Gantry(Bitmap plate, Pixels blank, Pixels bands, bool swap)
    {
        const int sx = 675, sy = 669, sw = 424, sh = 949, bleed = 12; // the sign in the texture
        var look = LookAt(plate);
        var (a, b) = swap ? (look.Light, look.Main) : (look.Main, look.Light);
        var o = (byte[])blank.Data.Clone();
        const double white = 236; // the template's fabric
        for (var i = 0; i < o.Length; i += 4)
        {
            double fabric = bands.Data[i + 2] / 255.0, two = bands.Data[i + 1] / 255.0;
            if (fabric <= 0) continue;
            void Mix(int k, byte p, byte q) => o[i + k] = (byte)Math.Clamp(o[i + k] * (1 - fabric + fabric * (p + (q - p) * two) / white), 0, 255);
            Mix(0, a.B, b.B); Mix(1, a.G, b.G); Mix(2, a.R, b.R);
        }
        using var clean = look.Clean.ToBitmap();
        using var big = Draw(sh, sw, c => c.DrawImage(clean, look.Box, new Rect(0, 0, sh, sw)));
        var art = Pixels.Of(big);
        // the plate's own line runs on past the sign's edge: no other colour shows in its rounded corners
        var rim = (sw * 3 / 5 * sh + 5) * 4;
        for (var y = -bleed; y < sh + bleed; y++)
            for (var x = -bleed; x < sw + bleed + 28; x++)
            {
                var i = ((sy + y) * blank.W + sx + x) * 4;
                // a quarter turn clockwise: the top of the plate is on the right
                var inside = x >= 0 && x < sw && y >= 0 && y < sh;
                var j = inside ? ((sw - 1 - x) * sh + y) * 4 : 0;
                var t = inside ? art.Data[j + 3] / 255.0 : 0;
                for (var k = 0; k < 3; k++) o[i + k] = (byte)Math.Clamp((art.Data[rim + k] * (1 - t) + art.Data[j + k] * t) * Math.Min(blank.Data[i + k] / white, 1), 0, 255);
            }
        return new Pixels(blank.W, blank.H, o);
    }

    static (int W, int H, ushort[] U, ushort[] V, byte[] Shade)? _gantry;

    static (int W, int H, ushort[] U, ushort[] V, byte[] Shade) GantryView(string file)
    {
        if (_gantry is { } g) return g;
        using var z = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        var b = ms.ToArray().AsSpan();
        int w = BinaryPrimitives.ReadUInt16LittleEndian(b), h = BinaryPrimitives.ReadUInt16LittleEndian(b[2..]), n = w * h;
        var u = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(b.Slice(4, 2 * n)).ToArray();
        var v = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(b.Slice(4 + 2 * n, 2 * n)).ToArray();
        _gantry = (w, h, u, v, b.Slice(4 + 4 * n, n).ToArray());
        return _gantry.Value;
    }

    /// <summary>The gantry seen from the front wearing a texture (flat light: not the game's look).</summary>
    public static Pixels OnGantry(Pixels tex, string viewFile)
    {
        var (w, h, u, v, shade) = GantryView(viewFile);
        var o = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            if (shade[i] == 0) continue;
            var t = (v[i] * tex.H / 2048 * tex.W + u[i] * tex.W / 2048) * 4;
            for (var k = 0; k < 3; k++) o[4 * i + k] = (byte)(tex.Data[t + k] * shade[i] / 255);
            o[4 * i + 3] = 255;
        }
        return new Pixels(w, h, o);
    }

    static FormattedText Text(string s, double size, IBrush brush) =>
        new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("fonts:Inter#Inter"), weight: FontWeight.Bold), size, brush);

    /// <summary>The wide sticker on the square race-number plate, where the game puts it.</summary>
    public static Bitmap OnNumberPlate(Bitmap sticker) => Draw(832, 832, c =>
    {
        c.DrawRectangle(Brushes.White, null, new Rect(0, 0, 832, 832), 40, 40);
        c.DrawImage(sticker, new Rect(sticker.Size), new Rect(16, 16, 800, 240));
        var n = Text("12", 460, Brushes.Black);
        c.DrawText(n, new Point((832 - n.Width) / 2, 265));
    });

    /// <summary>The livery icon at its real size in a list, next to itself enlarged.</summary>
    public static Bitmap InLiveryList(Bitmap icon)
    {
        using var big = new RenderTargetBitmap(new PixelSize(240, 240), new Vector(96, 96));
        using (var c = big.CreateDrawingContext())
        using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None })) c.DrawImage(icon, new Rect(icon.Size), new Rect(0, 0, 240, 240));
        return Draw(560, 240, c =>
        {
            c.DrawImage(big, new Rect(0, 0, 240, 240));
            c.FillRectangle(new SolidColorBrush(Color.Parse("#26FFFFFF")), new Rect(280, 88, 280, 64));
            c.DrawImage(icon, new Rect(icon.Size), new Rect(288, 96, 48, 48));
            c.DrawText(Text("01", 20, Brushes.White), new Point(352, 108));
        });
    }
}
