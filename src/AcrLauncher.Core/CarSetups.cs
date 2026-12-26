using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

/// <summary>One saved car setup, as the game keeps it in CarSetupsDataSaveSlot.sav.</summary>
public sealed class CarSetup
{
    public string Car { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    /// <summary>When the game saved it (FDateTime ticks).</summary>
    public long Ticks { get; set; }
    public string GameVersion { get; set; } = "";
    /// <summary>The stage it was made on (a track row).</summary>
    public string Track { get; set; } = "";
    public List<string> Surfaces { get; set; } = [];
    public List<string> Weathers { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    /// <summary>Setting key ("Wheels.FrontLeft.Camber") → value as the game writes it ("-3.300000",
    /// "(Discs:Row)"), in the game's order.</summary>
    public List<KeyValuePair<string, string>> Values { get; set; } = [];
    /// <summary>Fields in front of the name whose meaning isn't known; kept as read.</summary>
    public int Unknown1 { get; set; }
    public byte Unknown2 { get; set; } = 0xFF;
    public int Unknown3 { get; set; } = 1;

    [JsonIgnore]
    public DateTime? Saved => Ticks > 0 && Ticks < DateTime.MaxValue.Ticks ? new DateTime(Ticks) : null;

    public string? Get(string key) => Values.FirstOrDefault(v => v.Key == key).Value;

    public CarSetup Clone() => new()
    {
        Car = Car, Name = Name, Author = Author, Ticks = Ticks, GameVersion = GameVersion, Track = Track,
        Surfaces = [.. Surfaces], Weathers = [.. Weathers], Tags = [.. Tags], Values = [.. Values],
        Unknown1 = Unknown1, Unknown2 = Unknown2, Unknown3 = Unknown3,
    };
}

/// <summary>The game's setup save (CarSetupsDataSaveSlot.sav): a GVAS header, then a "CarSetupsSaveGameData" blob
/// [size][version][car count]{[car][setup count]{setup}}. The blob is rebuilt on save; the header is kept byte for
/// byte. A file that doesn't come back identical when read and written again is never written.</summary>
public sealed class CarSetupFile
{
    const string Marker = "CarSetupsSaveGameData";
    byte[] _head = [], _tail = [];
    public int Version { get; private set; } = 1;
    public List<CarSetup> Setups { get; } = [];
    public string? FilePath { get; private set; }
    public DateTime WrittenUtc { get; private set; }
    /// <summary>False when the file didn't read back byte for byte; such a file is only shown, never written.</summary>
    public bool CanWrite { get; private set; }

    public static string DefaultPath =>
        Path.Combine(GameInstall.SavedDir, "SaveGames", "CarSetupsDataSaveSlot.sav");

    public static CarSetupFile? TryLoad(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path)) { error = "No setups saved yet (" + path + " not found)."; return null; }
            byte[] data;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                data = new byte[fs.Length];
                fs.ReadExactly(data);
            }
            var f = Parse(data);
            f.FilePath = path;
            f.WrittenUtc = File.GetLastWriteTimeUtc(path);
            return f;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    public static CarSetupFile Parse(byte[] d)
    {
        if (d.Length < 4 || d[0] != 'G' || d[1] != 'V' || d[2] != 'A' || d[3] != 'S')
            throw new InvalidDataException("Not a game save (no GVAS header).");
        var mark = Encoding.ASCII.GetBytes(Marker + "\0");
        var at = d.AsSpan().IndexOf(mark);
        if (at < 4) throw new InvalidDataException("No setups in this save (" + Marker + " not found).");
        var r = new Reader(d, at + mark.Length);
        var f = new CarSetupFile { _head = d[..r.Pos] };
        var size = r.I32();
        var start = r.Pos;
        if (size < 8 || start + size > d.Length) throw new InvalidDataException("Setup data size is out of range.");
        f.Version = r.I32();
        var cars = r.I32();
        for (var c = 0; c < cars; c++)
        {
            var car = r.Str();
            var n = r.I32();
            for (var k = 0; k < n; k++)
            {
                var s = new CarSetup { Car = car, Unknown1 = r.I32(), Unknown2 = r.U8(), Unknown3 = r.I32() };
                s.Name = r.Str(); s.Author = r.Str(); s.Ticks = r.I64();
                s.GameVersion = r.Str();
                var inner = r.Str();
                if (!string.Equals(inner, car, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Setup \"{s.Name}\" names car {inner}, under {car}.");
                s.Track = r.Str();
                s.Surfaces = r.List(); s.Weathers = r.List(); s.Tags = r.List();
                var m = r.Count();
                for (var i = 0; i < m; i++) s.Values.Add(new(r.Str(), r.Str()));
                f.Setups.Add(s);
            }
        }
        if (r.Pos != start + size) throw new InvalidDataException("Setup data didn't end where its size says.");
        f._tail = d[r.Pos..];
        f.CanWrite = f.ToBytes().AsSpan().SequenceEqual(d);
        return f;
    }

    public byte[] ToBytes()
    {
        var body = new Writer();
        body.I32(Version);
        var cars = Setups.Select(s => s.Car).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        body.I32(cars.Count);
        foreach (var car in cars)
        {
            var list = Setups.Where(s => string.Equals(s.Car, car, StringComparison.OrdinalIgnoreCase)).ToList();
            body.Str(list[0].Car);
            body.I32(list.Count);
            foreach (var s in list)
            {
                body.I32(s.Unknown1); body.U8(s.Unknown2); body.I32(s.Unknown3);
                body.Str(s.Name); body.Str(s.Author); body.I64(s.Ticks);
                body.Str(s.GameVersion); body.Str(s.Car); body.Str(s.Track);
                body.List(s.Surfaces); body.List(s.Weathers); body.List(s.Tags);
                body.I32(s.Values.Count);
                foreach (var (k, v) in s.Values) { body.Str(k); body.Str(v); }
            }
        }
        var payload = body.ToArray();
        var outp = new MemoryStream();
        outp.Write(_head);
        outp.Write(BitConverter.GetBytes(payload.Length));
        outp.Write(payload);
        outp.Write(_tail);
        return outp.ToArray();
    }

    public IEnumerable<CarSetup> ForCar(string car) =>
        Setups.Where(s => string.Equals(s.Car, car, StringComparison.OrdinalIgnoreCase));

    public CarSetup? Find(string car, string name) =>
        ForCar(car).FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A name not used yet by this car: "Name", else "Name (2)", "Name (3)"…</summary>
    public string FreeName(string car, string name, CarSetup? except = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Setup" : name.Trim();
        bool Taken(string n) => ForCar(car).Any(s => s != except && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(name)) return name;
        for (var i = 2; ; i++) if (!Taken($"{name} ({i})")) return $"{name} ({i})";
    }

    /// <summary>Adds a copy under a free name, after the car's other setups.</summary>
    public CarSetup Add(CarSetup s)
    {
        var copy = s.Clone();
        copy.Name = FreeName(copy.Car, copy.Name);
        var last = Setups.FindLastIndex(x => string.Equals(x.Car, copy.Car, StringComparison.OrdinalIgnoreCase));
        Setups.Insert(last < 0 ? Setups.Count : last + 1, copy);
        return copy;
    }

    /// <summary>Writes the file in place (atomically). Refused when the file didn't read back byte for byte or was
    /// changed on disk since it was read. The first write keeps the original as ".launcher.bak"; every write keeps
    /// the file it replaces as ".launcher.prev".</summary>
    public void Save()
    {
        if (FilePath == null) throw new InvalidOperationException("This setup file wasn't read from disk.");
        if (!CanWrite) throw new InvalidOperationException("The setup save has a layout this launcher doesn't fully understand, so it isn't written.");
        if (File.Exists(FilePath) && File.GetLastWriteTimeUtc(FilePath) != WrittenUtc)
            throw new IOException("The setup save changed on disk since it was read (did the game save?). Read it again first.");
        var bytes = ToBytes();
        Parse(bytes); // what we write must read back
        var bak = FilePath + ".launcher.bak";
        if (File.Exists(FilePath))
        {
            if (!File.Exists(bak)) File.Copy(FilePath, bak);
            File.Copy(FilePath, FilePath + ".launcher.prev", overwrite: true);
        }
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, FilePath, overwrite: true);
        WrittenUtc = File.GetLastWriteTimeUtc(FilePath);
    }

    // ---- shareable file (.acrsetup, JSON) ----

    public const string ShareExtension = ".acrsetup";
    const string ShareFormat = "acr-launcher-setup";

    sealed class Share
    {
        public string Format { get; set; } = ShareFormat;
        public int FormatVersion { get; set; } = 1;
        public CarSetup Setup { get; set; } = new();
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string ToShareJson(CarSetup s) => JsonSerializer.Serialize(new Share { Setup = s }, Json);

    public static CarSetup FromShareJson(string json)
    {
        var sh = JsonSerializer.Deserialize<Share>(json, Json) ?? throw new InvalidDataException("Empty setup file.");
        if (sh.Format != ShareFormat) throw new InvalidDataException("Not a setup file from this launcher.");
        if (sh.FormatVersion > 1) throw new InvalidDataException("This setup file was made by a newer launcher.");
        var s = sh.Setup;
        if (string.IsNullOrWhiteSpace(s.Car)) throw new InvalidDataException("The setup file doesn't name a car.");
        if (s.Values.Count == 0) throw new InvalidDataException("The setup file has no settings.");
        if (s.Values.Any(v => string.IsNullOrEmpty(v.Key) || v.Value == null))
            throw new InvalidDataException("The setup file has an empty setting.");
        return s;
    }

    /// <summary>Characters Windows refuses in a file name (same on every OS, so shared names stay portable).</summary>
    static readonly char[] BadNameChars = Path.GetInvalidFileNameChars()
        .Concat("<>:\"/\\|?*").Concat(Enumerable.Range(0, 32).Select(i => (char)i)).Distinct().ToArray();

    /// <summary>A file name for a setup ("Car - Name.acrsetup") with characters Windows refuses taken out.</summary>
    public static string ShareFileName(CarSetup s)
    {
        var n = $"{s.Car} - {s.Name}";
        foreach (var c in BadNameChars) n = n.Replace(c, '_');
        return n + ShareExtension;
    }

    // ---- UE archive primitives ----

    sealed class Reader(byte[] d, int pos)
    {
        public int Pos = pos;
        void Need(int n) { if (n < 0 || Pos + n > d.Length) throw new InvalidDataException("Setup save ends early."); }
        public int I32() { Need(4); var v = BitConverter.ToInt32(d, Pos); Pos += 4; return v; }
        public long I64() { Need(8); var v = BitConverter.ToInt64(d, Pos); Pos += 8; return v; }
        public byte U8() { Need(1); return d[Pos++]; }
        public int Count() { var n = I32(); if (n < 0 || n > 100_000) throw new InvalidDataException("Bad count in setup save."); return n; }
        public string Str()
        {
            var n = I32();
            if (n == 0) return "";
            if (n > 0)
            {
                Need(n);
                var s = Encoding.Latin1.GetString(d, Pos, n - 1);
                Pos += n;
                return s;
            }
            var chars = -n;
            Need(chars * 2);
            var u = Encoding.Unicode.GetString(d, Pos, (chars - 1) * 2);
            Pos += chars * 2;
            return u;
        }
        public List<string> List() { var n = Count(); var l = new List<string>(n); for (var i = 0; i < n; i++) l.Add(Str()); return l; }
    }

    sealed class Writer
    {
        readonly MemoryStream _m = new();
        public void I32(int v) => _m.Write(BitConverter.GetBytes(v));
        public void I64(long v) => _m.Write(BitConverter.GetBytes(v));
        public void U8(byte v) => _m.WriteByte(v);
        public void Str(string s)
        {
            if (s.Length == 0) { I32(0); return; }
            if (s.All(c => c < 0x80))
            {
                I32(s.Length + 1);
                _m.Write(Encoding.ASCII.GetBytes(s));
                _m.WriteByte(0);
            }
            else
            {
                I32(-(s.Length + 1));
                _m.Write(Encoding.Unicode.GetBytes(s));
                _m.Write([0, 0]);
            }
        }
        public void List(List<string> l) { I32(l.Count); foreach (var s in l) Str(s); }
        public byte[] ToArray() => _m.ToArray();
    }
}

/// <summary>Setup value rules shared by the window and the tests.</summary>
public static class SetupValue
{
    /// <summary>Onto the game's step (counted from the minimum when there is one), then inside the bounds the game
    /// gives; a missing bound or step isn't applied.</summary>
    public static double Snap(double v, double? min, double? max, double? step, bool whole)
    {
        if (step is { } s and > 0)
        {
            var from = min ?? 0;
            v = from + Math.Round((v - from) / s) * s;
        }
        if (min is { } lo && v < lo) v = lo;
        if (max is { } hi && v > hi) v = hi;
        return whole ? Math.Round(v) : Math.Round(v, 6);
    }

    /// <summary>As the game writes it: "-3.300000" for numbers, plain digits for whole numbers and on/off.</summary>
    public static string Format(double v, bool whole) => whole
        ? ((long)Math.Round(v)).ToString(System.Globalization.CultureInfo.InvariantCulture)
        : v.ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
}
