using System.IO.Compression;

namespace AcrLauncher.Core;

/// <summary>
/// The shine the game's own livery icons have: a light band along the top and darker edges, drawn into the 48 × 48 picture.
/// Icons made without it look flat beside them. The Mod library's pictures do the same (shining in .github/mod-library/update.py).
/// </summary>
public static class LiveryShine
{
    public const int Size = 48;

    /// <summary>The overlay, two bytes a pixel: its grey and how much it covers. The same picture as .github/mod-library/shine_48.png.</summary>
    const string Packed =
        "eNozOWKxxWa17RKqw2VWq823GB9x2OYzP2RyRG9EDxjCaMphb8gU74X228IWlTf3Fc3MnJ0+Ox1EzsykDpye3VNU2ha2JGPWvKLjsfeCHgY9DXgacA9MUg4f" +
        "Bt0LOhI3qzh1dua0JXnXw976f/T95v3NG0JSA771vxK2KC99RkzPhNizjh8s/pp8sfhm9tvsG1XgF4sPFiecemMjei2qfG27Fe+JvhP+LwjB1ID/Be+Jtim7" +
        "O5rWKRfzGXMJMtAA8AhzmSiUKhdzGDII0MJ8BkEWYzmg+ez6tDUf6H6+oex+WpvPaUyr8GE1oVP40C5+i2ns/mIau5/W+bd4iOcvWsavMI3DR4DG5ZsA2P2l" +
        "Q7p8LqaL+UO9fOMb4u4fyvVvKa3Tz9BNn5D2w5AuH0ppXH4WD/n2eSmNy4dSLhNmUQZWahvOxckqzmAiVy5fxWbLqAi0QZC6kFWcSZnFSbZOpo0thMGCQZdB" +
        "B4ypBhn1GawYQqS6pOYyFTDEMoQwBFEZhjHGMRaJzxbbwDyZsY2hAQjrgBBCUg4bGBoZ2hiniGwQPcK4nmEZIxgyLAFhakCwacsYNwgdAQCk8fPL";
    static readonly byte[] Over = Unpack();
    static byte[] Unpack()
    {
        using var z = new ZLibStream(new MemoryStream(Convert.FromBase64String(Packed)), CompressionMode.Decompress);
        var b = new byte[Size * Size * 2];
        z.ReadExactly(b);
        return b;
    }

    /// <summary>Puts the shine on an icon (48 × 48, four bytes a pixel, the last one its alpha), unless it has it. True when it was put on.</summary>
    public static bool Add(byte[] pixels)
    {
        if (pixels.Length != Size * Size * 4) throw new ArgumentException("not 48 x 48", nameof(pixels));
        if (Has(pixels)) return false;
        for (var i = 0; i < Size * Size; i++)
        {
            double a = Over[i * 2 + 1] / 255.0, under = pixels[i * 4 + 3] / 255.0, all = a + under * (1 - a);
            if (a == 0) continue;
            for (var c = 0; c < 3; c++) pixels[i * 4 + c] = (byte)Math.Round((Over[i * 2] * a + pixels[i * 4 + c] * under * (1 - a)) / all);
            pixels[i * 4 + 3] = (byte)Math.Round(all * 255);
        }
        return true;
    }

    /// <summary>Whether the edges look like the colours beside them with the shine over them, rather than like those colours as they are.</summary>
    public static bool Has(byte[] pixels)
    {
        var clear = Enumerable.Range(0, Size * Size).Where(i => Over[i * 2 + 1] == 0).ToList();
        int left = clear.Min(i => i % Size), right = clear.Max(i => i % Size), top = clear.Min(i => i / Size), bottom = clear.Max(i => i / Size);
        double plain = 0, lit = 0;
        for (var i = 0; i < Size * Size; i++)
        {
            var a = Over[i * 2 + 1] / 255.0;
            if (a < 0.12) continue;
            var beside = Math.Clamp(i / Size, top, bottom) * Size + Math.Clamp(i % Size, left, right);
            for (var c = 0; c < 3; c++)
            {
                double p = pixels[i * 4 + c], b = pixels[beside * 4 + c];
                plain += Math.Abs(p - b);
                lit += Math.Abs(p - (b * (1 - a) + Over[i * 2] * a));
            }
        }
        return lit < plain / 2;
    }
}
