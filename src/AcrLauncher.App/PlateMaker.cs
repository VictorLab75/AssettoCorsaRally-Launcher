using AcrLauncher.Core;
using SkiaSharp;

namespace AcrLauncher.App;

/// <summary>What is written on a plate, its colours and its picture.</summary>
sealed record PlateText(string Design, string Name, string Top, PlateColours Colours, string? Picture = null);

/// <summary>Draws rally plates: one drawing per design of <see cref="PlateRules.Designs"/>, all in the template's shape
/// (483 x 219) with its line as wide as the template's. The road, its heights and the ticked landscapes shape them.</summary>
sealed class PlateMaker : IDisposable
{
    const float W = 483, H = 219, Mid = 241.5f;
    static readonly SKColor White = new(233, 232, 232), Ink = new(22, 26, 34);

    readonly PlateFacts _f;
    readonly PlateText _l;
    readonly SKCanvas _c;
    readonly SKBitmap _art;
    readonly float _k;
    readonly SKColor _main, _second, _accent, _on, _small;
    readonly Random _rnd;

    PlateMaker(PlateFacts f, PlateText l, float k)
    {
        (_f, _l, _k) = (f, l, k);
        _art = new SKBitmap((int)(W * k), (int)(H * k), SKColorType.Bgra8888, SKAlphaType.Premul);
        _c = new SKCanvas(_art);
        _c.Scale(k);
        (_main, _second, _accent) = (SKColor.Parse(l.Colours.Main), SKColor.Parse(l.Colours.Second), SKColor.Parse(l.Colours.Accent));
        _on = On(_main);
        _small = Apart(_accent, _main) >= 55 ? _accent : _on;
        _rnd = new Random(f.Seed);
    }

    public void Dispose() { _c.Dispose(); _art.Dispose(); }

    /// <summary>A plate at k times the game's size, as PNG.</summary>
    public static byte[] Png(PlateFacts f, PlateText l, float k)
    {
        using var m = new PlateMaker(f, l, k);
        using var b = m.Draw();
        using var d = b.Encode(SKEncodedImageFormat.Png, 100);
        return d.ToArray();
    }

    // --- the land's colours ---

    sealed record Land(SKColor Sky, SKColor Sun, SKColor Far, SKColor Near, SKColor TreeLight, SKColor TreeDark, SKColor Rock, SKColor Soil);
    static SKColor C(uint v) => new(0xff000000 | v);
    Land Ground => _f.Land switch
    {
        "savanna" => new(C(0xFABE5C), C(0xFFEEAA), C(0xD6803A), C(0x9E542C), C(0x3A3C1E), C(0x3A3C1E), C(0xDEA064), C(0xD8865A)),
        "desert" => new(C(0xFCD696), C(0xFFF6D6), C(0xE09454), C(0xB86034), C(0x40683E), C(0x284C30), C(0xECB47C), C(0xECC492)),
        "winter" => new(C(0xB0CEE8), C(0xFAFAF0), C(0xDEEAF4), C(0x7092B8), C(0x285C54), C(0x184042), White, White),
        "nordic" => new(C(0xCEE6F4), C(0xFFF0BE), C(0x78A882), C(0x3A745C), C(0x1E543E), C(0x123A2E), C(0xAACE8E), C(0xDED4C0)),
        "alpine" => new(C(0xBCD8F0), C(0xFFF4C8), C(0x96ACC8), C(0x467856), C(0x1C583C), C(0x103C2C), C(0xBAC6D6), C(0xDED8CE)),
        "coast" => new(C(0xC8E6F6), C(0xFFECA0), C(0x70A674), C(0x1E74B0), C(0x245E3E), C(0x164430), C(0xE2D2AE), C(0xEEE0C4)),
        "dry" => new(C(0xFCE2A8), C(0xFFF8DC), C(0xD2A062), C(0x92743E), C(0x3A5A30), C(0x264226), C(0xE6BE86), C(0xECD4AC)),
        "tropic" => new(C(0xC4EAE8), C(0xFFEE96), C(0x54B082), C(0x1A745C), C(0x0C4A38), C(0x0C4A38), C(0x7AC898), C(0xD49E76)),
        _ => new(C(0xCEE6F4), C(0xFFF0B4), C(0x92BE70), C(0x4A844A), C(0x225C34), C(0x144028), C(0xAACE8E), C(0xDED4C0)),
    };
    SKColor Rock => _f.SnowCaps ? White : Ground.Rock;
    static readonly SKColor Shade = new(44, 56, 84);

    // --- small tools ---

    static double Bright(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
    static double Apart(SKColor a, SKColor b) => Math.Abs(Bright(a) - Bright(b));
    static SKColor On(SKColor ground) => Bright(ground) > 150 ? Ink : White;
    static SKColor Mix(SKColor a, SKColor b, double t) => new((byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t), (byte)(a.Blue + (b.Blue - a.Blue) * t));

    static SKPaint Fill(SKColor c) => new() { Color = c, IsAntialias = true };
    static SKPaint Pen(SKColor c, float w) => new() { Color = c, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    static SKPath Shape(IEnumerable<(float X, float Y)> pts) { var p = new SKPath(); p.AddPoly(pts.Select(q => new SKPoint(q.X, q.Y)).ToArray()); return p; }
    void Poly(SKColor c, params (float X, float Y)[] pts) { using var p = Shape(pts); using var b = Fill(c); _c.DrawPath(p, b); }
    void Rect(float x0, float y0, float x1, float y1, SKColor c) { using var b = Fill(c); _c.DrawRect(x0, y0, x1 - x0, y1 - y0, b); }
    void Disc(float x, float y, float r, SKColor c) { using var b = Fill(c); _c.DrawCircle(x, y, r, b); }
    void Oval(float x, float y, float a, float b, SKColor c) { using var p = Fill(c); _c.DrawOval(x, y, a, b, p); }
    void Line(IEnumerable<(float X, float Y)> pts, float w, SKColor c)
    {
        using var p = new SKPath();
        p.AddPoly(pts.Select(q => new SKPoint(q.X, q.Y)).ToArray(), false);
        using var b = Pen(c, w);
        _c.DrawPath(p, b);
    }
    float Next(double a, double b) => (float)(a + (b - a) * _rnd.NextDouble());
    static float Sin(double v) => (float)Math.Sin(v);
    static float Cos(double v) => (float)Math.Cos(v);

    /// <summary>The template's outline, i pixels further in.</summary>
    static SKPath Outline(float i)
    {
        float r = Math.Max(8 - i, 1), x0 = 6 + i, x1 = 477 - i, y0 = 54 + i, y1 = 207 - i, big = 221.7f - i, dy = 221.7f - y0, dx = MathF.Sqrt(big * big - dy * dy);
        var p = new SKPath();
        p.MoveTo(x0, y0 + r); p.ArcTo(x0, y0, x0 + r, y0, r);
        p.LineTo(Mid - dx, y0);
        p.ArcTo(new SKRect(Mid - big, 221.7f - big, Mid + big, 221.7f + big), (float)(Math.Atan2(-dy, -dx) * 180 / Math.PI), (float)((Math.Atan2(-dy, dx) - Math.Atan2(-dy, -dx)) * 180 / Math.PI), false);
        p.LineTo(x1 - r, y0); p.ArcTo(x1, y0, x1, y0 + r, r);
        p.LineTo(x1, y1 - r); p.ArcTo(x1, y1, x1 - r, y1, r);
        p.LineTo(x0 + r, y1); p.ArcTo(x0, y1, x0, y1 - r, r);
        p.Close();
        return p;
    }

    // --- lettering ---

    static readonly Dictionary<string, SKTypeface> Faces = [];
    static SKTypeface Face(string file, string text)
    {
        SKTypeface face;
        lock (Faces)
            if (!Faces.TryGetValue(file, out face!))
                Faces[file] = face = SKTypeface.FromFile(Path.Combine(PresentationViewModel.KitDir, "fonts", file + ".ttf")) ?? SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        // a script the font doesn't have: one of Windows' own that does
        foreach (var rune in text.EnumerateRunes())
            if (rune.Value > 32 && face.GetGlyph(rune.Value) == 0)
                return SKFontManager.Default.MatchCharacter(null, SKFontStyle.Bold, null, rune.Value) ?? face;
        return face;
    }

    const string Cond = "Roboto-BoldCondensed", Black = "Roboto-Black", Slant = "Roboto-BlackItalic", Poster = "Oswald-Bold", Round = "Lato-Black", Thin = "Roboto-Light",
        Serif = "DejaVuSerif-Bold", SerifSlant = "DejaVuSerif-BoldItalic";

    /// <summary>A line of text as an outline, its capitals 100 high and standing on 0.</summary>
    static SKPath Letters(string text, string font, float track = 0)
    {
        using var f = new SKPaint { Typeface = Face(font, text), TextSize = 200 };
        using var cap = f.GetTextPath("H", 0, 0);
        var k = cap.TightBounds.Height > 1 ? 100 / cap.TightBounds.Height : 0.7f;
        var all = new SKPath();
        if (track == 0) { using var t = f.GetTextPath(text, 0, 0); all.AddPath(t); }
        else
        {
            float x = 0;
            foreach (var r in text.EnumerateRunes())
            {
                var s = r.ToString();
                using var t = f.GetTextPath(s, 0, 0);
                all.AddPath(t, x, 0);
                x += f.MeasureText(s) + track * 200;
            }
        }
        all.Transform(SKMatrix.CreateScale(k, k));
        return all;
    }

    /// <summary>Text whose capitals fill y0…y1, not wider than <paramref name="max"/>: it is narrowed down to <paramref name="narrow"/>, then
    /// made smaller; short text may be widened. Accents and tails stay inside the box too.</summary>
    /// <returns>its left and right end.</returns>
    (float Left, float Right) Put(string text, float x, float y0, float y1, string font, SKColor colour, char at = 'c', float max = 440, float narrow = 1, float wide = 1, float track = 0)
    {
        using var p = Fitted(text, x, y0, y1, font, at, max, narrow, wide, track);
        if (p == null) return (x, x);
        using var b = Fill(colour);
        _c.DrawPath(p, b);
        return (p.TightBounds.Left, p.TightBounds.Right);
    }

    static SKPath? Fitted(string text, float x, float y0, float y1, string font, char at, float max, float narrow, float wide, float track)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var p = Letters(text.Trim(), font, track);
        var b = p.TightBounds;
        if (b.Width < 1 || b.Height < 1) { p.Dispose(); return null; }
        // over 4 %, so that the round letters' overshoot doesn't count as an accent
        float up = -b.Top > 104 ? -b.Top : 100, down = b.Bottom > 4 ? b.Bottom : 0;
        var ky = (y1 - y0) / (up + down);
        var kx = ky * wide;
        if (b.Width * kx > max)
        {
            kx = Math.Max(max / b.Width, ky * narrow);
            if (b.Width * kx > max) { var s = max / (b.Width * kx); kx *= s; ky *= s; }
        }
        var left = at == 'l' ? x : at == 'r' ? x - b.Width * kx : x - b.Width * kx / 2;
        var m = SKMatrix.CreateScale(kx, ky);
        m.TransX = left - b.Left * kx;
        m.TransY = y1 - down * ky;
        p.Transform(m);
        return p;
    }

    /// <summary>Text between a curve above it and a straight foot.</summary>
    void PutUnder(string text, float half, Func<float, float> top, float foot, string font, SKColor colour)
    {
        using var p = Letters(text, font);
        var b = p.TightBounds;
        if (b.Width < 1 || b.Height < 1) return;
        half = Math.Min(half, b.Width * 0.68f * 1.2f / 2);
        float up = Math.Max(-b.Top, 100), down = Math.Max(b.Bottom, 0);
        SKPoint At(SKPoint q)
        {
            var x = Mid - half + (q.X - b.Left) / b.Width * 2 * half;
            var t = top(x);
            return new SKPoint(x, t + (q.Y + up) / (up + down) * (foot - t));
        }
        using var o = new SKPath { FillType = p.FillType };
        using var it = p.CreateRawIterator();
        var pt = new SKPoint[4];
        SKPathVerb v;
        while ((v = it.Next(pt)) != SKPathVerb.Done)
            switch (v)
            {
                case SKPathVerb.Move: o.MoveTo(At(pt[0])); break;
                case SKPathVerb.Line:
                    for (var i = 1; i <= 12; i++) o.LineTo(At(new SKPoint(pt[0].X + (pt[1].X - pt[0].X) * i / 12, pt[0].Y + (pt[1].Y - pt[0].Y) * i / 12)));
                    break;
                case SKPathVerb.Quad or SKPathVerb.Conic:
                    for (var i = 1; i <= 8; i++)
                    {
                        float t = i / 8f, u = 1 - t;
                        o.LineTo(At(new SKPoint(u * u * pt[0].X + 2 * u * t * pt[1].X + t * t * pt[2].X, u * u * pt[0].Y + 2 * u * t * pt[1].Y + t * t * pt[2].Y)));
                    }
                    break;
                case SKPathVerb.Cubic:
                    for (var i = 1; i <= 10; i++)
                    {
                        float t = i / 10f, u = 1 - t, a = u * u * u, d = 3 * u * u * t, e = 3 * u * t * t, g = t * t * t;
                        o.LineTo(At(new SKPoint(a * pt[0].X + d * pt[1].X + e * pt[2].X + g * pt[3].X, a * pt[0].Y + d * pt[1].Y + e * pt[2].Y + g * pt[3].Y)));
                    }
                    break;
                case SKPathVerb.Close: o.Close(); break;
            }
        using var ink = Fill(colour);
        _c.DrawPath(o, ink);
    }

    string Name => _l.Name.Trim().ToUpperInvariant();
    string Top => _l.Top.Trim().ToUpperInvariant();
    static string Title(string s) => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());

    /// <summary>The name in two lines, as even as its words allow.</summary>
    (string First, string Second) Split()
    {
        var w = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 2) return ("", Name);
        var cut = Enumerable.Range(1, w.Length - 1).MinBy(i => Math.Abs(string.Join(" ", w[..i]).Length - string.Join(" ", w[i..]).Length * 0.8));
        return (string.Join(" ", w[..cut]), string.Join(" ", w[cut..]));
    }

    // --- shared motifs ---

    /// <summary>The road's heights as a ridge, its small bumps left out.</summary>
    List<(float X, float Y)> Ridge(float x0, float y0, float x1, float y1, double loose, bool back = false)
    {
        var z = back ? Enumerable.Reverse(_f.Heights).ToArray() : _f.Heights;
        var pts = z.Select((v, i) => (X: (float)(x0 + (x1 - x0) * i / (z.Length - 1)), Y: (float)(y1 - (y1 - y0) * v))).ToList();
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        void Cut(int a, int b)
        {
            var (far, at) = (0.0, -1);
            double dx = pts[b].X - pts[a].X, dy = pts[b].Y - pts[a].Y, len = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1e-6);
            for (var i = a + 1; i < b; i++)
            {
                var d = Math.Abs(dx * (pts[i].Y - pts[a].Y) - dy * (pts[i].X - pts[a].X)) / len;
                if (d > far) (far, at) = (d, i);
            }
            if (far <= loose) return;
            keep[at] = true;
            Cut(a, at); Cut(at, b);
        }
        Cut(0, pts.Count - 1);
        return pts.Where((_, i) => keep[i]).ToList();
    }
    void Under(List<(float X, float Y)> ridge, SKColor c) => Poly(c, [(ridge[0].X, 260), .. ridge, (ridge[^1].X, 260)]);

    /// <summary>Pointed mountains, one per slice of the stage and as tall as the road is high there, fitted into a box.</summary>
    void Peaks(float x0, float x1, float top, float foot, SKColor light, SKColor dark, int count)
    {
        var n = _f.Heights.Length;
        var shapes = new List<(float H, (float X, float Y)[] Body, (float X, float Y)[] Shade)>();
        for (var i = 0; i < count; i++)
        {
            int a = n * i / count, b = n * (i + 1) / count, k = Enumerable.Range(a, b - a).MaxBy(j => _f.Heights[j]);
            float h = (float)(34 + 66 * _f.Heights[k]), x = 283 * (i + 0.25f + 0.5f * (k - a) / (b - a)) / count, l = h * Next(0.72, 1.0), r = h * Next(0.72, 1.0);
            (float X, float Y) P(double dx, double up) => ((float)(x + dx), (float)(100 - h * up));
            (float X, float Y)[] right = [P(r * .24, .76), P(r * .34, .72), P(r * .66, .31), P(r, 0)];
            shapes.Add((h, [P(-l, 0), P(-l * .62, .36), P(-l * .5, .42), P(-l * .2, .83), P(0, 1), .. right],
                [P(0, 1), .. right, P(r * .3, 0), P(r * .16, .24), P(r * .26, .36), P(-l * .02, .5), P(r * .1, .64)]));
        }
        float lo = shapes.Min(s => s.Body.Min(p => p.X)), hi = shapes.Max(s => s.Body.Max(p => p.X)), high = shapes.Min(s => s.Body.Min(p => p.Y));
        (float X, float Y) Fit((float X, float Y) p) => (x0 + (p.X - lo) / (hi - lo) * (x1 - x0), top + (p.Y - high) / (100 - high) * (foot - top));
        foreach (var s in shapes.OrderByDescending(s => s.H)) { Poly(light, s.Body.Select(Fit).ToArray()); Poly(dark, s.Shade.Select(Fit).ToArray()); }
    }

    void Trees(float foot)
    {
        var (l, d) = (Ground.TreeLight, Ground.TreeDark);
        if (_f.Trees == "vines") { Vines(foot, l, d); return; }
        (float X, float H)[] spots = _f.Trees is "pine" or "acacia" or "cactus" or "palm" ? [(44, 62), (90, 40), (438, 64), (392, 40)]
            : [(26, 46), (50, 64), (80, 44), (106, 30), (457, 46), (433, 66), (403, 42), (378, 28)];
        foreach (var (at, high) in spots)
        {
            float x = at + Next(-4, 4), y = foot + 2, h = high * Next(0.92, 1.06);
            switch (_f.Trees)
            {
                case "fir": Fir(x, y, h, l, d); break;
                case "round": Leafy(x, y, h * .9f, l, d); break;
                case "cypress": Cypress(x, y, h, l, d); break;
                case "pine": Umbrella(x, y, h, l, d, .14f); break;
                case "acacia": Umbrella(x, y, h, l, d, .09f); break;
                case "cactus": Cactus(x, y, h * .95f, l, d); break;
                case "palm": Palm(x, y, h * .92f, d, at < Mid ? .18f : -.18f); break;
            }
        }
    }
    void Fir(float x, float y, float h, SKColor l, SKColor d)
    {
        for (var i = 0; i < 3; i++)
        {
            float t = y - h + h * i * .26f, b = t + h * .46f, w = h * (.17f + .085f * i);
            Poly(d, (x, t), (x - w, b), (x, b - h * .03f), (x + w, b));
            if (l != d) Poly(l, (x, t), (x - w, b), (x, b - h * .03f));
        }
    }
    void Leafy(float x, float y, float h, SKColor l, SKColor d)
    {
        Poly(d, (x - h * .04f, y), (x + h * .04f, y), (x + h * .03f, y - h * .5f), (x - h * .03f, y - h * .5f));
        foreach (var (a, b, r) in new[] { (-.17f, .52f, .17f), (.17f, .52f, .17f), (0f, .74f, .2f) }) Disc(x + a * h, y - b * h, r * h, d);
        foreach (var (a, b, r) in new[] { (-.2f, .56f, .12f), (.1f, .56f, .11f), (-.05f, .8f, .13f) }) Disc(x + a * h, y - b * h, r * h, l);
    }
    void Cypress(float x, float y, float h, SKColor l, SKColor d)
    {
        var side = Enumerable.Range(0, 14).Select(i => (X: h * .12f * Sin(Math.PI * Math.Min(1, Math.Pow(i / 13.0, .75))), Y: y - h + h * .97f * i / 13)).ToList();
        var back = Enumerable.Reverse(side).Select(s => (x - s.X, s.Y)).ToList();
        Poly(d, [(x, y - h), .. side.Select(s => (x + s.X, s.Y)), .. back]);
        Poly(l, [(x, y - h), (x, y), .. back]);
    }
    void Umbrella(float x, float y, float h, SKColor l, SKColor d, float flat)
    {
        Line([(x, y), (x + h * .03f, y - h * .72f)], h * .06f, d);
        foreach (var a in new[] { -.26f, .28f }) Line([(x + h * .01f, y - h * .45f), (x + a * h, y - h * .78f)], h * .04f, d);
        Oval(x + h * .02f, y - h * .82f, h * .46f, h * flat, d);
        if (l != d) Oval(x - h * .05f, y - h * .87f, h * .32f, h * flat * .6f, l);
    }
    void Cactus(float x, float y, float h, SKColor l, SKColor d)
    {
        Line([(x, y), (x, y - h)], h * .17f, d);
        Line([(x, y - h * .35f), (x - h * .26f, y - h * .38f), (x - h * .26f, y - h * .7f)], h * .12f, d);
        Line([(x, y - h * .5f), (x + h * .26f, y - h * .52f), (x + h * .26f, y - h * .86f)], h * .12f, d);
        Line([(x - h * .03f, y - h * .06f), (x - h * .03f, y - h * .96f)], h * .035f, l);
    }
    void Palm(float x, float y, float h, SKColor c, float lean)
    {
        var trunk = Enumerable.Range(0, 13).Select(t => (X: x + lean * h * t * t / 144f, Y: y - h * t / 12f)).ToList();
        for (var i = 0; i < 12; i++) Line([trunk[i], trunk[i + 1]], h * (.075f - .0025f * i), c);
        var (tx, ty) = trunk[^1];
        foreach (var (ang, len) in new[] { (-165, .46f), (-135, .42f), (-100, .34f), (-62, .36f), (-32, .44f), (-5, .47f), (168, .4f), (18, .38f) })
        {
            var r = ang * Math.PI / 180;
            List<(float X, float Y)> up = [], low = [];
            for (var k = 0; k <= 12; k++)
            {
                float t = k / 12f, sx = tx + Cos(r) * len * h * t, sy = ty + Sin(r) * len * h * t + .3f * h * t * t, w = h * .055f * Sin(Math.PI * Math.Min(1, t * .92 + .08));
                up.Add((sx, sy - w));
                low.Insert(0, (sx, sy + w * .35f));
            }
            Poly(c, [.. up, .. low]);
        }
    }
    void Vines(float foot, SKColor l, SKColor d)
    {
        foreach (var s in new[] { -1, 1 })
        {
            var x = Mid + s * 236;
            Poly(l, (x + s * 8, foot), (x + s * 8, foot - 40), (x - s * 55, foot - 26), (x - s * 118, foot));
            for (var i = 0; i < 9; i++) Line([(x - s * (8 + i * 13.5f), foot), (x - s * (1 + i * 7.2f), foot - 38 + i * 2.1f)], 2.6f, d);
        }
    }
    void Wave(float y, float high, float length, float at, SKColor c) =>
        Poly(c, [(0, 260), .. Enumerable.Range(0, 163).Select(i => (i * 3f, y + high * Sin(i * 3 / length + at))), (486, 260)]);

    /// <summary>How far each point of the road lies beside its middle line, -1…1, small bends evened out.</summary>
    double[] Sway(double sigma)
    {
        var a = _f.Bends;
        var o = new double[a.Length];
        var n = (int)(3 * sigma);
        for (var i = 0; i < a.Length; i++)
        {
            double s = 0, w = 0;
            for (var k = -n; k <= n; k++) { var g = Math.Exp(-k * k / (2 * sigma * sigma)); s += g * a[Math.Clamp(i + k, 0, a.Length - 1)]; w += g; }
            o[i] = s / w;
        }
        var mid = (o.Max() + o.Min()) / 2;
        var most = Math.Max((o.Max() - o.Min()) / 2, 1e-6);
        return o.Select(v => (v - mid) / most).ToArray();
    }

    // --- putting it together ---

    SKBitmap Draw()
    {
        var (line, inner) = Design();
        _c.Flush();
        var b = new SKBitmap(_art.Width, _art.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var c = new SKCanvas(b);
        c.Clear();
        c.Scale(_k);
        using var all = Outline(0);
        // the template's shadow
        using (var s = new SKPaint { Color = new SKColor(0, 0, 0, 141), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3) })
        {
            c.Save(); c.Translate(0, 5); c.DrawPath(all, s); c.Restore();
        }
        using (var p = Fill(line)) c.DrawPath(all, p);
        if (inner is { } i) { using var second = Outline(3.2f); using var p = Fill(i); c.DrawPath(second, p); }
        using var hole = Outline(inner != null ? 6.6f : 4);
        c.ClipPath(hole, SKClipOperation.Intersect, true);
        using var q = new SKPaint { FilterQuality = SKFilterQuality.High };
        c.DrawBitmap(_art, new SKRect(0, 0, W, H), q);
        c.Flush();
        return b;
    }

    /// <summary>Draws the picture and says how its edge is: the line's colour, and that of a thin second line inside it.</summary>
    (SKColor Line, SKColor? Inner) Design() => _l.Design switch
    {
        "peaks" => DrawPeaks(), "road" => DrawRoad(), "arch" => DrawArch(), "flag" => DrawFlag(), "sun" => DrawSun(), "waves" => DrawWaves(), "contours" => DrawContours(), "lake" => DrawLake(),
        "badge" => DrawBadge(), "greek" => DrawGreek(), "hairpins" => DrawHairpins(), "lights" => DrawLights(), "split" => DrawSplit(), "picture" when _l.Picture != null => DrawPicture(), _ => DrawLand(),
    };

    (SKColor, SKColor?) DrawPeaks()
    {
        _c.Clear(_main);
        var light = Apart(Rock, _main) < 40 ? Mix(_main, Ink, .35) : Rock;
        Peaks(112, 371, 17, 112.5f, light, Mix(light, Shade, .36), 3);
        Rect(0, 112, W, H, _main);
        Put(Name, Mid, 119, 171, Cond, _on, max: 437, narrow: .8f, wide: 1.2f);
        Rect(0, 178, W, H, _small);
        Put(Top, Mid, 184, 198, Cond, Apart(_main, _small) >= 55 ? _main : On(_small), max: 420, track: .3f);
        return (_main, _on);
    }

    (SKColor, SKColor?) DrawRoad()
    {
        _c.Clear(_main);
        var d = Sway(11);
        // far away and narrow at the top, wide at the bottom
        var r = d.Select((v, i) =>
        {
            var q = (float)Math.Pow(i / (d.Length - 1.0), 1.7);
            return (X: 308 + 80 * q + (float)v * 62 * (.25f + .75f * q), Y: 8 + 208 * q, W: 3 + 127 * q);
        }).ToArray();
        void Strip(float a, float b, SKColor c, int from = 0, int to = int.MaxValue) // a, b: parts of the width beside the middle
        {
            var part = r.Where((_, i) => i >= from && i <= to).ToList();
            if (part.Count > 1) Poly(c, [.. part.Select(p => (p.X + p.W * a, p.Y)), .. Enumerable.Reverse(part).Select(p => (p.X + p.W * b, p.Y))]);
        }
        var road = _f.Surface == "Gravel" ? Ground.Soil : White;
        if (Apart(road, _main) < 45) road = Mix(_main, Ink, .75);
        Strip(-.61f, .61f, _second);
        Strip(-.5f, .5f, road);
        var mark = Apart(_main, road) >= 45 ? _main : Ink;
        if (_f.Surface is "Tarmac" or "") for (var i = 4; i < r.Length - 16; i += 33) Strip(-.045f, .045f, mark, i, i + 16);
        else { Strip(-.31f, -.17f, Mix(road, mark, .26)); Strip(.17f, .31f, Mix(road, mark, .26)); }
        // the name keeps clear of the road beside it
        float Room(float a, float b) => Math.Clamp(r.Where(p => p.Y >= a - 4 && p.Y <= b + 4).Select(p => p.X - p.W * .61f).DefaultIfEmpty(300).Min() - 34, 90, 300);
        var (one, two) = Split();
        if (one != "")
        {
            Put(Top, 24, 72, 94, Slant, _small, 'l', Room(72, 94));
            Put(one, 24, 104, 134, Slant, _on, 'l', Room(104, 134), .72f);
            Put(two, 24, 143, 187, Slant, _on, 'l', Room(143, 187), .72f);
        }
        else
        {
            Put(Top, 24, 86, 114, Slant, _small, 'l', Room(86, 114));
            Put(two, 24, 126, 180, Slant, _on, 'l', Room(126, 180), .68f);
        }
        return (_main, _on);
    }

    (SKColor, SKColor?) DrawArch()
    {
        _c.Clear(_main);
        for (var j = 0; j < 3; j++)
        {
            float o = j * 13, w = j * 11;
            Poly(_second, (0, 64 + o), (62 - w, 64 + o), (54 - w, 72 + o), (0, 72 + o));
            Poly(_second, (W, 64 + o), (421 + w, 64 + o), (429 + w, 72 + o), (W, 72 + o));
        }
        Under(Ridge(0, 158, W, 188, 1.6), _small);
        Put(Top, Mid, 25, 43, Cond, _small, max: 170, track: .08f);
        PutUnder(Name, 179.5f, x => 50 + (x - Mid) * (x - Mid) / 32400 * 30, 148, Cond, _on);
        return (_main, _small);
    }

    (SKColor, SKColor?) DrawLand()
    {
        var g = Ground;
        _c.Clear(g.Sky);
        Disc(Mid, 66, 50, g.Sun);
        if (_f.Mountains) Peaks(52, 431, 34, 124, Mix(g.Far, White, _f.SnowCaps ? .82 : .22), Mix(g.Far, Shade, .12), 4);
        else Under(Ridge(0, _f.Hills ? 56 : 68, W, 116, .6), g.Far);
        if (_f.Coast || _f.Lakes)
        {
            var sea = _f.Coast ? C(0x1E74B0) : C(0x3C7CAC);
            Rect(0, 92, W, H, sea);
            foreach (var (x, y, l) in new[] { (130f, 99f, 40f), (318f, 98f, 46f), (150f, 118f, 30f), (345f, 117f, 24f) }) Line([(x, y), (x + l, y)], 2, Mix(sea, White, .5));
        }
        else Under(Ridge(-40, 80, 523, 94, .6, true), g.Near);
        Trees(122);
        Rect(0, 122, W, H, _main);
        Put(Top, Mid, 98, 114, Cond, White, max: 200, track: .09f);
        Put(Name, Mid, 135, 190, Cond, _small, max: 437, narrow: .8f, wide: 1.2f);
        return (_main, _on);
    }

    (SKColor, SKColor?) DrawFlag()
    {
        if (PlateRules.FlagOf(_f.Country) is not { } flag) return DrawBadge();
        var col = flag.Colours.Select(SKColor.Parse).ToArray();
        if (flag.Kind == "cross")
        {
            _c.Clear(col[0]);
            _c.Save();
            _c.RotateDegrees(-7, 128, 92);
            for (var i = 1; i < col.Length; i++)
            {
                var w = col.Length == 2 ? 22 : i == 1 ? 30 : 15;
                Rect(-80, 92 - w, 600, 92 + w, col[i]);
                Rect(128 - w, -160, 128 + w, 380, col[i]);
            }
            _c.Restore();
            var ink = On(col[0]) == White ? White : col[1];
            Put(Name, 459, 146, 190, Cond, ink, 'r', 272, .7f, 1.15f);
            Put(Top, 238, 20, 38, Cond, ink, max: 110, track: .08f);
            return (ink, null);
        }
        var n = col.Length;
        if (flag.Kind == "disc") { _c.Clear(col[0]); Disc(Mid, 92, 84, col[1]); }
        else
            for (var i = 0; i < n; i++)
                if (flag.Kind == "h") Rect(0, i == 0 ? 0 : 8 + 200f * i / n, W, H, col[i]);
                else { var x = i == 0 ? -99 : W * i / n; Poly(col[i], (x + 34, 0), (W + 99, 0), (W + 99, H), (x - 34, H)); }
        // the name on a label across it
        var ground = Bright(_main) > 170 ? Ink : _main;
        Rect(0, 107, W, 177, White);
        Rect(0, 112, W, 172, ground);
        Put(Name, Mid, 121, 163, Cond, On(ground), max: 430, narrow: .8f, wide: 1.2f);
        SKColor At(float x, float y) => flag.Kind switch
        {
            "v" => col[Math.Clamp((int)((x - 34 * (1 - 2 * y / H)) / W * n), 0, n - 1)],
            "h" => col[Math.Clamp((int)((y - 8) / 200 * n), 0, n - 1)],
            _ => (x - Mid) * (x - Mid) + (y - 92) * (y - 92) < 84 * 84 ? col[1] : col[0],
        };
        Put(Top, Mid, flag.Kind == "h" && n == 3 ? 36 : 56, flag.Kind == "h" && n == 3 ? 62 : 84, Cond, On(At(Mid, flag.Kind == "h" && n == 3 ? 50 : 70)), max: 130, track: .08f);
        return (ground, null);
    }

    (SKColor, SKColor?) DrawSun()
    {
        var g = Ground;
        var warm = _f.Land is "dry" or "desert" or "savanna" or "coast";
        var (ray, sky) = warm ? (C(0xFABA46), C(0xEE962C)) : (Mix(g.Sky, White, .45), Mix(g.Sky, C(0x5A96C8), .35));
        var dark = Bright(_main) > 150 ? Ink : Mix(_main, SKColors.Black, Bright(_main) > 50 ? .5 : .2);
        _c.Clear(sky);
        const float cy = 112;
        for (var i = 0; i < 36; i += 2)
        {
            double a = (i * 10 + 5) * Math.PI / 180, b = (i * 10 + 15) * Math.PI / 180;
            Poly(ray, (Mid, cy), (Mid + 420 * Cos(a), cy + 420 * Sin(a)), (Mid + 420 * Cos(b), cy + 420 * Sin(b)));
        }
        Disc(Mid, cy - 18, 55, warm ? C(0xFFECAA) : C(0xFFF6D2));
        // one peak per slice of the road, as high as it; the tallest stands before the sun
        const int slices = 7;
        var z = Enumerable.Range(0, slices).Select(i => (float)_f.Heights.Skip(_f.Heights.Length * i / slices).Take(_f.Heights.Length / slices).Max()).ToList();
        var big = z.IndexOf(z.Max());
        z = Enumerable.Range(0, slices).Select(i => z[(i + big + slices - slices / 2) % slices]).ToList();
        List<(float X, float Y)> tops = [], ridge = [(-20, 150)];
        for (var i = 0; i < slices; i++)
        {
            var middle = i == slices / 2;
            float x = 10 + i * 77.2f + (middle ? 0 : Next(-12, 12)), y = (middle ? 38 : 60) + (1 - z[i]) * 34 + (middle ? 0 : Next(0, 12));
            if (i > 0) ridge.Add(((tops[^1].X + x) / 2 + Next(-8, 8), Math.Max(tops[^1].Y, y) + Next(12, 22)));
            tops.Add((x, y));
            ridge.Add((x, y));
        }
        ridge.Add((W + 20, 140));
        Under(ridge, dark);
        if (_f.SnowCaps)
            foreach (var (x, y) in tops)
            {
                var h = y < 60 ? 22f : 13;
                Poly(White, (x, y), (x + h * .9f, y + h * .98f), (x + h * .45f, y + h * .72f), (x + h * .1f, y + h * 1.2f), (x - h * .35f, y + h * .75f), (x - h * .8f, y + h * .9f));
            }
        Put(Name, Mid, 124, 175, Poster, warm ? ray : White, max: 420, narrow: .8f, wide: 1.25f);
        Put(Top, Mid, 183, 197, Cond, White, max: 420, track: .3f);
        return (dark, null);
    }

    (SKColor, SKColor?) DrawWaves()
    {
        var paper = C(0xFAF7EE);
        SKColor[] sea = _f.Land is "winter" or "nordic" ? [C(0xB4D2E4), C(0x6EA0C4), C(0x2E6A98), C(0x12385E)] : [C(0x96DED8), C(0x3AB4BC), C(0x007C96), C(0x004868)];
        _c.Clear(paper);
        // the sun in the plate's liveliest colour
        static float Vivid(SKColor c) => Math.Max(c.Red, Math.Max(c.Green, c.Blue)) - Math.Min(c.Red, Math.Min(c.Green, c.Blue)) + c.Red * .5f;
        var sun = new[] { _main, _second, _accent }.Where(c => Apart(c, paper) > 45).DefaultIfEmpty(C(0xE22830)).MaxBy(Vivid);
        using (var p = Fitted(Title(_l.Name), 32, 62, 118, SerifSlant, 'l', 330, .78f, 1, 0))
        {
            var right = p?.TightBounds.Right ?? 100;
            if (right < 375) Disc(Math.Max((right + 474) / 2, 400), 92, 29, sun); else Disc(392, 44, 24, sun);
            if (p != null) { using var b = Fill(sea[3]); _c.DrawPath(p, b); }
        }
        Put(Title(_l.Top), 216, 22, 42, SerifSlant, sun, max: 150);
        for (var i = 0; i < 4; i++) Wave(new[] { 131f, 148, 167, 188 }[i], 6.5f - i * .4f, 34 - i, Next(0, 6), sea[i]);
        return (sea[2], null);
    }

    (SKColor, SKColor?) DrawContours()
    {
        const int nx = 161, ny = 73; // a cell every 3 pixels
        var z = new double[nx, ny];
        // the ground between the road's points: what lies near weighs most
        var m = _f.Map.Where((_, i) => i % 4 == 0).ToArray();
        (double X, double Y, double Z)[] at;
        if (m.Length > 2)
        {
            double x0 = m.Min(p => p.X), y0 = m.Min(p => p.Y), w = Math.Max(m.Max(p => p.X) - x0, 1), h = Math.Max(m.Max(p => p.Y) - y0, 1);
            var turn = h > w * 1.1; // a road that runs north lies down on the plate
            at = m.Select(p => (A: (p.X - x0) / w, B: (p.Y - y0) / h, p.Z)).Select(p => turn ? (30 + 420 * p.B, 195 - 175 * p.A, p.Z) : (30 + 420 * p.A, 20 + 175 * p.B, p.Z)).ToArray();
        }
        else at = Enumerable.Range(0, 50).Select(i => (30 + 420.0 * i / 49, 20 + 175 * _f.Bends[i * 6], _f.Heights[i * 6])).ToArray();
        var bumps = Enumerable.Range(0, 22).Select(_ => (Kx: (_rnd.NextDouble() - .5) * .1, Ky: (_rnd.NextDouble() - .5) * .1, P: _rnd.NextDouble() * 6.28)).ToArray();
        for (var j = 0; j < ny; j++)
            for (var i = 0; i < nx; i++)
            {
                double x = i * 3, y = j * 3, s = 0, w = 1e-9;
                foreach (var p in at) { var g = 1 / Math.Pow((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y) + 160, 1.6); s += g * p.Z; w += g; }
                z[i, j] = s / w * 1.5 + bumps.Sum(b => Math.Sin(b.Kx * x + b.Ky * y + b.P)) * .035;
            }
        double lo = z.Cast<double>().Min(), hi = z.Cast<double>().Max() + 1e-9;
        var paper = C(0xF4EAD0);
        var tint = Mix(Ground.Rock, C(0xE28C3C), .35);
        using (var small = new SKBitmap(nx, ny, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            for (var j = 0; j < ny; j++) for (var i = 0; i < nx; i++) small.SetPixel(i, j, Mix(paper, tint, .75 * (z[i, j] - lo) / (hi - lo)));
            using var q = new SKPaint { FilterQuality = SKFilterQuality.High };
            _c.DrawBitmap(small, new SKRect(-1.5f, -1.5f, nx * 3 - 1.5f, ny * 3 - 1.5f), q);
        }
        var ink = Mix(tint, C(0x6E3C14), .6);
        const int steps = 24;
        var cut = new List<SKPoint>(4);
        for (var l = 1; l < steps; l++)
        {
            var level = lo + (hi - lo) * l / steps;
            void Side(double p, double q, float px, float py, float qx, float qy)
            {
                if (p < level == q < level) return;
                var t = (float)((level - p) / (q - p));
                cut.Add(new((px + (qx - px) * t) * 3, (py + (qy - py) * t) * 3));
            }
            using var path = new SKPath();
            for (var j = 0; j < ny - 1; j++)
                for (var i = 0; i < nx - 1; i++)
                {
                    double a = z[i, j], b = z[i + 1, j], c = z[i + 1, j + 1], d = z[i, j + 1];
                    cut.Clear();
                    Side(a, b, i, j, i + 1, j); Side(b, c, i + 1, j, i + 1, j + 1); Side(c, d, i + 1, j + 1, i, j + 1); Side(d, a, i, j + 1, i, j);
                    for (var k = 0; k + 1 < cut.Count; k += 2) { path.MoveTo(cut[k]); path.LineTo(cut[k + 1]); }
                }
            using var pen = Pen(ink, l % 4 == 0 ? 1.3f : .6f);
            _c.DrawPath(path, pen);
        }
        var ground = Bright(_main) > 170 ? _second : _main;
        Rect(0, 118, W, 178, ground);
        var on = On(ground);
        var two = Apart(_accent, ground) >= 55 ? _accent : on;
        var side = Put(Top, 459, 137, 159, Black, two, 'r', 110, .8f).Left;
        Put(Name, 24, 128, 168, Black, on, 'l', Math.Max(side - 42, 150), .68f, 1.1f);
        return (ground, null);
    }

    (SKColor, SKColor?) DrawLake()
    {
        var (high, low) = _f.Snow ? (C(0x6E96C4), C(0xF0DCE0)) : (C(0x5C96C8), C(0xFFDEB4));
        var dark = C(0x0E2C48);
        using (var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(0, 112), [high, low], SKShaderTileMode.Clamp) }) _c.DrawRect(0, 0, W, 114, p);
        if (_f.Hills || _f.Mountains) Under(Ridge(0, 62, W, 108, .8), Mix(low, C(0x5C7CA0), .55));
        foreach (var (foot, h, c, step) in new[] { (112f, 34f, C(0x7096B0), 13f), (113f, 52f, C(0x2E5C7A), 19f), (114f, 70f, dark, 27f) })
        {
            for (float x = -10; x < 500; x += step * Next(.55, 1.05))
            {
                var size = h * (.35f + .75f * Math.Abs(x - Mid) / Mid) * Next(.8, 1.15);
                if (_f.Trees is "round" or "pine" or "vines") Leafy(x, foot + 3, size * .95f, c, c); else Fir(x, foot + 3, size, c, c);
            }
            Rect(0, foot - 2, W, foot + 2, c);
        }
        _c.Flush();
        // the water: the shore upside down, darker
        using (var copy = _art.Copy())
        {
            _c.Save();
            _c.ClipRect(new SKRect(0, 114, W, H));
            _c.Translate(0, 228); _c.Scale(1, -1);
            using var q = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(1.1f, .5f) };
            _c.DrawBitmap(copy, new SKRect(0, 0, W, H), q);
            _c.Restore();
        }
        using (var p = Fill(C(0x0A2E54).WithAlpha(125))) _c.DrawRect(0, 114, W, H, p);
        Rect(0, 113.4f, W, 114.6f, C(0xD6E8F0));
        Put(_l.Name.Trim().ToLowerInvariant(), Mid, 130, 190, Round, White, max: 420, narrow: .85f);
        Put(Top, Mid, 26, 39, Round, White, max: 220, track: .4f);
        return (dark, null);
    }

    (SKColor, SKColor?) DrawBadge()
    {
        var band = Apart(_accent, _main) >= 55 ? _accent : Apart(_second, _main) >= 45 ? _second : _on;
        var g = Ground;
        _c.Clear(_main);
        for (var i = -3; i < 14; i++) Poly(Mix(_main, Bright(_main) > 40 ? SKColors.Black : White, .14), (i * 38, H), (i * 38 + 19, H), (i * 38 + 99, 0), (i * 38 + 80, 0));
        const float cy = 112;
        Disc(Mid, cy, 104, band); Disc(Mid, cy, 97, _main);
        _c.Save();
        using (var round = new SKPath()) { round.AddCircle(Mid, cy, 92); _c.ClipPath(round, SKClipOperation.Intersect, true); }
        Rect(0, 0, W, H, g.Sky);
        if (_f.Mountains) Peaks(128, 356, 34, 126, Rock, Mix(Rock, Shade, .4), 3);
        else { Disc(Mid + 30, 62, 20, g.Sun); Under(Ridge(140, _f.Hills ? 62 : 84, 343, 112, .5), g.Far); }
        var wet = _f.Coast || _f.Lakes;
        var field = wet ? C(0x14609A) : _f.Snow ? C(0xC8DAEA) : g.Near;
        Wave(110, wet ? 3 : 6, wet ? 13 : 24, 1, wet ? C(0x2E86BE) : _f.Snow ? White : Mix(g.Near, g.Far, .5));
        Wave(wet ? 122 : 134, wet ? 3 : 6, wet ? 14 : 30, 4, field);
        _c.Restore();
        foreach (var s in new[] { -1, 1 })
        {
            Poly(Mix(band, SKColors.Black, .2), (Mid + s * 172, 118), (Mid + s * 226, 118), (Mid + s * 212, 141), (Mid + s * 226, 164), (Mid + s * 172, 164));
            Poly(Mix(band, SKColors.Black, .5), (Mid + s * 172, 156), (Mid + s * 196.5f, 156), (Mid + s * 172, 164));
        }
        Rect(45, 110, 438, 156, band);
        Put(Name, Mid, 118, 148, Black, Apart(_main, band) >= 70 ? _main : On(band), max: 366, narrow: .72f, wide: 1.2f);
        Put(Top, Mid, 168, 187, Black, On(field), max: 120, track: .07f);
        return (_main, band);
    }

    (SKColor, SKColor?) DrawGreek()
    {
        _c.Clear(_main);
        var light = Bright(_main) > 150 ? _second : White;
        Rect(0, 160, W, H, light);
        const float u = 5, ky = 168;
        for (var i = -1; i < 14; i++)
            foreach (var (a, b, e, f) in new[] { (0, 0, 7, 1), (0, 0, 1, 6), (6, 0, 7, 4), (3, 3, 7, 4), (3, 2, 4, 4), (0, 5, 8, 6) })
                Rect(4 + i * u * 8 + a * u, ky + b * u, 4 + i * u * 8 + e * u, ky + f * u, _main);
        foreach (var s in new[] { -1, 1 })
        {
            var stem = Enumerable.Range(0, 40).Select(i => 1.35 - 2.35 * i / 39).Select(t => (X: Mid + s * 58 * Cos(t), Y: 62 + 42 * Sin(t))).ToList();
            Line(stem, 1.8f, light);
            for (var i = 3; i < 39; i += 4)
            {
                var (x, y) = stem[i];
                var an = Math.Atan2(stem[i + 1 > 39 ? 39 : i + 1].Y - y, stem[i + 1 > 39 ? 39 : i + 1].X - x);
                foreach (var o in new[] { .65, -.65 })
                {
                    var q = an + o;
                    (float, float) Leaf(double t, int side) => ((float)(x + Math.Cos(q) * 15 * t - Math.Sin(q) * 3.1 * Math.Sin(Math.PI * t) * side), (float)(y + Math.Sin(q) * 15 * t + Math.Cos(q) * 3.1 * Math.Sin(Math.PI * t) * side));
                    Poly(light, [.. Enumerable.Range(0, 9).Select(k => Leaf(k / 8.0, 1)), .. Enumerable.Range(0, 9).Select(k => Leaf(1 - k / 8.0, -1))]);
                }
            }
        }
        var ink = On(_main);
        Put(Top, Mid, 53, 67, Serif, ink, max: 84, track: .03f);
        Put(Name, Mid, 113, 150, Serif, ink, max: 420, narrow: .75f, track: Name.Length < 9 ? .2f : .06f);
        return (_main, light);
    }

    (SKColor, SKColor?) DrawHairpins()
    {
        var sky = _f.Land is "dry" or "desert" or "savanna" ? C(0xFCE8BE) : C(0xC4DEF0);
        var hill = Bright(_main) > 150 ? _second : _main;
        _c.Clear(sky);
        (float, float) top = (338, 18);
        Poly(hill, (0, H), (0, 172), (130, 166), (222, 142), (268, 88), (290, 66), top, (372, 58), (392, 64), (440, 112), (W, 134), (W, H));
        Poly(Mix(hill, SKColors.Black, .42), top, (372, 58), (392, 64), (440, 112), (W, 134), (W, H), (410, H), (372, 160), (392, 124), (356, 96), (364, 66));
        if (_f.SnowCaps) Poly(White, top, (372, 58), (380, 61), (360, 68), (350, 56), (340, 70), (326, 52), (306, 60), (290, 66));
        // as many bends up the mountain as the road has, within what stays readable
        var n = Math.Clamp(_f.Hairpins, 4, 8) + 1;
        List<(float X, float Y, float W)> road = [(212, 214, 8.5f), (250, 203, 8.5f)];
        for (var i = 0; i < n; i++)
        {
            float t = i / (n - 1f), y = 196 - 110 * MathF.Pow(t, .8f), next = 196 - 110 * MathF.Pow((i + 1) / (n - 1f), .8f), w = 8 - 5.4f * t, half = 70 * (1 - t) + 13, mid = 336 + 6 * t;
            var s = i % 2 == 0 ? 1 : -1;
            if (i > 0) road.Add((mid - s * half, y + (196 - 110 * MathF.Pow((i - 1) / (n - 1f), .8f) - y) * .42f, w));
            road.Add((mid + s * half, y, w));
            if (i < n - 1) road.Add((mid + s * (half + 1), y - (y - next) * .3f, w));
        }
        road.Add((343, 77, 2));
        for (var i = 0; i + 1 < road.Count; i++) Line([(road[i].X, road[i].Y), (road[i + 1].X, road[i + 1].Y)], road[i + 1].W, On(hill));
        var name = Apart(hill, sky) >= 70 ? hill : Ink;
        var (one, two) = Split();
        if (one == "" || Name.Length <= 9) { Put(Top, 24, 72, 88, Black, Ink, 'l', 180); Put(Name, 24, 96, 138, Black, name, 'l', 205, .62f); }
        else { Put(Top, 24, 64, 76, Black, Ink, 'l', 180); Put(one, 24, 82, 105, Black, name, 'l', 215, .7f); Put(two, 24, 111, 138, Black, name, 'l', 203, .66f); }
        return (hill, null);
    }

    (SKColor, SKColor?) DrawLights()
    {
        int w = _art.Width, h = _art.Height;
        (float Y, float A, float F, float P, SKColor C, float S)[] veils =
            [(96, 20, 46, Next(0, 2), C(0x28EB96), 54), (74, 16, 62, Next(2, 4), C(0x3CC8BE), 44), (60, 12, 50, Next(4, 6), C(0xAA50C8), 34)];
        var px = new SKColor[w * h];
        for (var i = 0; i < w; i++)
        {
            var x = i / _k;
            var v = veils.Select(q => (Edge: q.Y + q.A * Sin(x / q.F + q.P) + 6 * Sin(x / 17 + q.P), Ray: .62f + .22f * Sin(x / 5.1f + q.P) + .16f * Sin(x / 2.3f + q.P * 3), q.C, q.S)).ToArray();
            for (var j = 0; j < h; j++)
            {
                float y = j / _k, t = Math.Clamp(y / 150, 0, 1), r = 6 + 8 * t, g = 12 + 44 * t, b = 38 + 54 * t;
                foreach (var q in v)
                {
                    var d = q.Edge - y;
                    var s = (d > 0 ? MathF.Exp(-d / q.S * 1.6f) : MathF.Exp(d / 2.6f)) * q.Ray * .85f;
                    r += s * q.C.Red; g += s * q.C.Green; b += s * q.C.Blue;
                }
                px[j * w + i] = new SKColor((byte)Math.Min(r, 255), (byte)Math.Min(g, 255), (byte)Math.Min(b, 255));
            }
        }
        _c.Flush();
        _art.Pixels = px;
        for (var i = 0; i < 70; i++) Disc(Next(5, 478), Next(4, 95), new[] { .5f, .7f, 1.1f }[_rnd.Next(3)], C(0xE6F0FF));
        var snow = _f.Snow || _f.Surface == "";
        if (_f.Mountains) Under(Ridge(0, 92, W, 128, .8), C(0x0A1E3A));
        Wave(128, 4, 70, 1, snow ? C(0xB2CEE8) : C(0x0E2A3E));
        for (var x = 4f; x < W; x += Next(12, 26)) if (Math.Abs(x - Mid) > 70) Fir(x, 132, Next(24, 52), C(0x08182C), C(0x040E1E));
        Wave(140, 3, 60, 2, snow ? C(0xE8F0F8) : C(0x08182A));
        var ink = snow ? C(0x081E3E) : White;
        Put(Name, Mid, 147, 177, Thin, ink, max: 420, narrow: .8f, track: Name.Length < 12 ? .2f : .08f);
        Put(Top, Mid, 185, 197, Cond, ink, max: 400, track: .4f);
        return (C(0x060E28), null);
    }

    (SKColor, SKColor?) DrawSplit()
    {
        var pale = Bright(_main) > 170;
        var (left, right) = (pale ? _main : White, pale ? _second : _main);
        var d = Sway(9);
        var edge = d.Select((v, i) => (X: (float)(Mid + 10 * (1 - 2.0 * i / d.Length) + v * 34), Y: H * i / (d.Length - 1))).ToList();
        using var half = Shape([.. edge, (W + 9, H), (W + 9, -9), (edge[0].X, -9)]);
        using var other = Shape([.. edge, (-9, H), (-9, -9), (edge[0].X, -9)]);
        _c.Clear(left);
        using (var p = Fill(right)) _c.DrawPath(half, p);
        var ink = Apart(right, left) >= 60 ? right : Ink;
        // the letters change colour where the road crosses them
        using (var name = Fitted(Name, Mid, 110, 176, Black, 'c', 440, .62f, 1.15f, 0))
            if (name != null)
                foreach (var (side, c) in new[] { (other, ink), (half, left) })
                {
                    using var part = name.Op(side, SKPathOp.Intersect);
                    using var b = Fill(c);
                    if (part != null) _c.DrawPath(part, b);
                }
        Put(Top, 26, 75, 95, Black, ink, 'l', 165);
        return (ink, null);
    }

    (SKColor, SKColor?) DrawPicture()
    {
        _c.Clear(_main);
        using (var b = SKBitmap.Decode(_l.Picture))
            if (b != null)
            {
                var k = Math.Max(W / b.Width, H / b.Height);
                using var q = new SKPaint { FilterQuality = SKFilterQuality.High };
                _c.DrawBitmap(b, SKRect.Create((W - b.Width * k) / 2, (H - b.Height * k) / 2, b.Width * k, b.Height * k), q);
            }
        var ground = Bright(_main) > 170 ? _second : _main;
        using (var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 92), new(0, 138), [ground.WithAlpha(0), ground.WithAlpha(238)], SKShaderTileMode.Clamp) }) _c.DrawRect(0, 92, W, H, p);
        var on = On(ground);
        var two = Apart(_accent, ground) >= 55 ? _accent : on;
        Put(Top, Mid, 115, 129, Cond, two, max: 200, track: .12f);
        Put(Name, Mid, 138, 190, Cond, on, max: 437, narrow: .8f, wide: 1.2f);
        return (ground, on);
    }
}
