#nullable disable
using System.Globalization;
using System.Text.RegularExpressions;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Textures;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Exporters;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AcrLauncher.CarStudio;

/// <summary>
/// Car Studio runtime job straight from the player's game files: the car blueprint's visible parts (mesh, place,
/// per-slot material after component overrides and the standard livery), each part's mesh as glTF, every material
/// instance flattened onto the Car Studio master it belongs to, and the textures as PNG. Nothing of the game is
/// shipped: the runtime studio holds only our masters; this job points it at the exported files.
/// </summary>
public sealed class CarExport
{
    public sealed record Options(string PaksDir, IReadOnlyList<string> ModDirs, string Usmap, string OodleDll,
        string Car, string OutDir, string StudioData, IReadOnlyList<string> Views = null)
    {
        /// <summary>The DT_Liveries row to paint the car with; null: the car's standard livery.</summary>
        public string LiveryRow { get; init; }
        /// <summary>A livery of the player's own (its folder under Documents\My Games\acr\Liveries), put on as the game does.</summary>
        public string UserLivery { get; init; }
        /// <summary>With the extra lamps the car wears on a night stage (hidden on it the rest of the time).</summary>
        public bool NightPods { get; init; }
        /// <summary>The player's other mods, each with its containers, in the order they are tried: a car's files can be
        /// spread over several paks (a bundle), or the pak that lists the car isn't the one that holds it. One is opened
        /// only when the car needs a file nothing opened so far has.</summary>
        public IReadOnlyList<IReadOnlyList<string>> Others { get; init; } = [];

        /// <summary>The views rendered when none are named: the car-select 3/4 picture and the setup pictures.</summary>
        public static readonly string[] AllViews = ["34", "side", "back", "top"];
    }

    static readonly string[] SkipNames = ["Blur", "Driver", "Codriver", "CoDriver", "Pacenotes", "Particles", "Seatbelt",
        "Gloves", "Hands", "Hans", "Helmet", "Shoes", "Suit"];
    static readonly Regex StockPak = new(@"^(pakchunk\d+(optional)?-Windows|global)$", RegexOptions.IgnoreCase);

    readonly Options _o;
    readonly Action<string> _log;
    readonly List<string> _warn = [];
    DefaultFileProvider _p;
    JObject _studio;
    string _texDir, _meshDir;
    readonly Dictionary<string, string> _pngs = new(StringComparer.OrdinalIgnoreCase);       // texture path -> png
    readonly Dictionary<string, bool> _srgb = new(StringComparer.OrdinalIgnoreCase);

    public CarExport(Options o, Action<string> log) { _o = o; _log = log; }

    public List<string> Warnings => _warn;

    // ------------------------------------------------------------------ provider
    readonly AcrLauncher.Content.PakHandles _handles = new();   // the mods' containers: closed for certain at the end
    void Reg(string f) { if (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) _handles.Register(_p, f); else _p.RegisterVfs(f); }

    /// <summary>The car's name in its own files (its blueprint's), which the camera fits go by; <see cref="Options.Car"/> is its folder's.</summary>
    string _name = "";

    void Mount()
    {
        if (!string.IsNullOrEmpty(_o.OodleDll)) OodleHelper.Initialize(_o.OodleDll);
        _p = new DefaultFileProvider(_o.PaksDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
        _p.MappingsContainer = new FileUsmapTypeMappingsProvider(_o.Usmap, StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(_o.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
            if (StockPak.IsMatch(Path.GetFileNameWithoutExtension(f))) _p.RegisterVfs(f);
        foreach (var d in _o.ModDirs)
        {
            if (File.Exists(d)) { Reg(d); continue; }   // a container file (.utoc, or a pak-only .pak)
            var tocs = Directory.EnumerateFiles(d, "*.utoc", SearchOption.AllDirectories).ToList();
            foreach (var f in tocs) Reg(f);
            foreach (var f in Directory.EnumerateFiles(d, "*.pak", SearchOption.AllDirectories))
                if (!tocs.Any(t => Path.ChangeExtension(t, ".pak").Equals(f, StringComparison.OrdinalIgnoreCase))) _p.RegisterVfs(f);
        }
        // the launcher's merged tables (the game's effective DT_Cars / DT_Liveries, every mod's rows): read for the
        // car's standard livery only, by container (LiveryFromTables), so it never shadows a mod's own files
        var merged = Path.Combine(_o.PaksDir, "~mods", "AcrLauncher Merged Tables");
        if (Directory.Exists(merged))
            foreach (var f in Directory.EnumerateFiles(merged, "*.utoc")) Reg(f);
        _p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        _p.PostMount();
    }

    // ------------------------------------------------------------------ the other mods' paks
    List<(IReadOnlyList<string> Files, HashSet<string> Packages, HashSet<FPackageId> Ids)> _others;

    /// <summary>What each of the player's other mods holds (their directories only; the paks aren't opened).</summary>
    List<(IReadOnlyList<string> Files, HashSet<string> Packages, HashSet<FPackageId> Ids)> Others() => _others ??= _o.Others.Select(files =>
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Where(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)))
        {
            var r = AcrLauncher.Core.IoStoreToc.Read(f);
            foreach (var e in r.Files)
                if (VirtOf((r.MountPoint + e).Replace("../", "")) is { } v) names.Add(v);
        }
        return (files, names, names.Select(FPackageId.FromName).ToHashSet());
    }).Where(x => x.Item2.Count > 0).ToList();

    /// <summary>Opens the first of the other mods that <paramref name="has"/> what is missing; false when none has it.</summary>
    bool Bring(Func<HashSet<string>, HashSet<FPackageId>, bool> has)
    {
        var i = Others().FindIndex(x => has(x.Packages, x.Ids));
        if (i < 0) return false;
        var files = _others[i].Files;
        _others.RemoveAt(i);
        foreach (var f in files) Reg(f);
        _p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        _virt = null;
        _log("also read from " + Path.GetFileName(files[0]));
        return true;
    }

    /// <summary>Opens the other mods holding anything <paramref name="key"/> needs, directly or through what it uses.</summary>
    void BringImports(string key, CancellationToken ct)
    {
        if (_o.Others.Count == 0 || VirtOf(key) is not { } root) return;
        var have = new Dictionary<FPackageId, FPackageId[]>();
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ReadHeaders()
        {
            foreach (var v in _p.MountedVfs.OfType<IoStoreReader>().OrderByDescending(v => v.ReadOrder))
                if (read.Add(v.Path) && v.ContainerHeader is { } h)
                    for (var i = 0; i < h.PackageIds.Length && i < h.StoreEntries.Length; i++) have.TryAdd(h.PackageIds[i], h.StoreEntries[i].ImportedPackages);
        }
        ReadHeaders();
        var seen = new HashSet<FPackageId>();
        var todo = new Stack<FPackageId>([FPackageId.FromName(root)]);
        while (todo.TryPop(out var id))
        {
            if (!seen.Add(id)) continue;
            ct.ThrowIfCancellationRequested();
            if (!have.TryGetValue(id, out var needs))
            {
                if (!Bring((_, ids) => ids.Contains(id))) continue;   // nobody has it: exported without it, as before
                ReadHeaders();
                if (!have.TryGetValue(id, out needs)) continue;
            }
            foreach (var n in needs) todo.Push(n);
        }
    }

    const string TCars = "/DT_Cars.uasset", TLiveries = "/DT_Liveries.uasset";

    /// <summary>The car's standard livery DA (its first DT_Cars livery, as the game's car select shows it): read from
    /// the merged tables, then the mod's own containers, then the base game; null when no table has the car.</summary>
    /// <summary>A table's rows in every mounted copy: the merged tables first, then the mods', then the base game's.</summary>
    IEnumerable<JObject> Rows(string table)
    {
        int Rank(string path) => path.Contains("AcrLauncher Merged Tables", StringComparison.OrdinalIgnoreCase) ? 0
            : _o.ModDirs.Any(d => path.StartsWith(Path.GetFullPath(File.Exists(d) ? Path.GetDirectoryName(d)! : d), StringComparison.OrdinalIgnoreCase)) ? 1 : 2;
        foreach (var v in _p.MountedVfs.ToList().OrderBy(v => Rank(v.Path)))
            foreach (var gf in v.Files.Values.Where(f => f.Path.EndsWith(table, StringComparison.OrdinalIgnoreCase)))
            {
                JObject? rows = null;
                try { rows = JArray.Parse(JsonConvert.SerializeObject(_p.LoadPackage(gf).GetExports()))[0]["Rows"] as JObject; } catch { }
                if (rows != null) yield return rows;
            }
    }

    /// <summary>The car's DT_Cars row: the one whose blueprint is in Data/Vehicles/&lt;car&gt;/, else the row named like the car.</summary>
    JProperty? CarRow(JObject rows) =>
        rows.Properties().FirstOrDefault(r => r.Value.ToString(Formatting.None).Contains($"/Data/Vehicles/{_o.Car}/", StringComparison.OrdinalIgnoreCase))
        ?? rows.Property(_o.Car, StringComparison.OrdinalIgnoreCase);

    /// <summary>The blueprint package the car's DT_Cars row names ("/Game/JJSEvo/Evo8/Full/BC_Evo8_Full"): for a car kept
    /// outside Data/Vehicles, whose id is then its row's name; null when no table has the car.</summary>
    string? BlueprintFromTables()
    {
        foreach (var rows in Rows(TCars))
            if (CarRow(rows)?.Value["Asset"] is JToken a)
            {
                var ap = (string?)(a["AssetPathName"] ?? a);
                if (!string.IsNullOrEmpty(ap) && ap.StartsWith('/')) return ap.Split('.')[0];
            }
        return null;
    }

    string? LiveryFromTables(string? wanted = null)
    {
        string? first = wanted;
        foreach (var rows in wanted != null ? [] : Rows(TCars))
        {
            var row = CarRow(rows);
            first = (string?)(row?.Value["Liveries"] as JArray)?.FirstOrDefault()?["Row"];
            if (row != null) break;
        }
        if (string.IsNullOrEmpty(first)) return null;
        foreach (var rows in Rows(TLiveries))
            if (rows.Property(first, StringComparison.OrdinalIgnoreCase)?.Value["Asset"]?["AssetPathName"] is JToken a && (string?)a is { Length: > 0 } ap)
            {
                _log(wanted != null ? $"livery {first}" : $"livery {first} (the car's first in DT_Cars)");
                return ap.Substring(0, ap.LastIndexOf('.'));
            }
        return null;
    }

    /// <summary>The glTF writer fills the UV channels a mesh doesn't have with zeros; the game's vertex factories give a
    /// material reading one of those the mesh's last channel instead (JJ SimLab's Evo: one UV channel, M_CarDecals reads
    /// UV1: zeros painted the body with one corner texel and clipped parts by their ORM.r). Points every missing
    /// TEXCOORD_k at the last real channel's accessor; the channels changed (0: nothing to do).</summary>
    internal static int RepeatLastUv(string glb, int uvCount)
    {
        if (!File.Exists(glb)) return 0;
        var b = File.ReadAllBytes(glb);
        if (b.Length < 20 || BitConverter.ToUInt32(b, 0) != 0x46546C67 || BitConverter.ToUInt32(b, 16) != 0x4E4F534A) return 0;
        var jlen = (int)BitConverter.ToUInt32(b, 12);
        var j = JObject.Parse(System.Text.Encoding.UTF8.GetString(b, 20, jlen));
        var changed = new HashSet<int>();
        foreach (var pr in (j["meshes"] as JArray ?? []).SelectMany(m => m["primitives"] as JArray ?? []))
            if (pr["attributes"] is JObject at && at["TEXCOORD_" + (uvCount - 1)] is { } last)
                foreach (var p in at.Properties().ToList())
                    if (p.Name.StartsWith("TEXCOORD_") && int.TryParse(p.Name["TEXCOORD_".Length..], out var k) && k >= uvCount && !JToken.DeepEquals(p.Value, last))
                    { p.Value = last.DeepClone(); changed.Add(k); }
        if (changed.Count == 0) return 0;
        var js = System.Text.Encoding.UTF8.GetBytes(j.ToString(Formatting.None));
        var pad = (4 - js.Length % 4) % 4;
        var rest = b.AsSpan(20 + jlen);
        var o = new byte[20 + js.Length + pad + rest.Length];
        b.AsSpan(0, 12).CopyTo(o);
        BitConverter.GetBytes((uint)o.Length).CopyTo(o, 8);
        BitConverter.GetBytes((uint)(js.Length + pad)).CopyTo(o, 12);
        BitConverter.GetBytes(0x4E4F534Au).CopyTo(o, 16);
        js.CopyTo(o, 20);
        for (int i = 0; i < pad; i++) o[20 + js.Length + i] = 0x20;
        rest.CopyTo(o.AsSpan(20 + js.Length + pad));
        File.WriteAllBytes(glb + ".tmp", o);
        File.Move(glb + ".tmp", glb, true);
        return changed.Count;
    }

    Dictionary<string, string> _virt;

    /// <summary>Provider file key -> package path without extension ("acr/Content/A/B.uasset" -> "/Game/A/B"); null for other files.</summary>
    static string VirtOf(string k)
    {
        if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && !k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)) return null;
        var i = k.IndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var mount = k[..i].Split('/').Last();
        return "/" + (mount.Equals("acr", StringComparison.OrdinalIgnoreCase) ? "Game" : mount) + "/" + Path.ChangeExtension(k[(i + "/Content/".Length)..], null);
    }

    /// <summary>Object path ("/Game/A/B.B", "/Engine/..", a plugin mount "/dmrender/..") -> provider file key.</summary>
    string FileOf(string objectPath)
    {
        if (_virt == null)
        {
            _virt = new(StringComparer.OrdinalIgnoreCase);
            foreach (var k in _p.Files.Keys)
                if (VirtOf(k) is { } v) _virt.TryAdd(v, k);
        }
        var p = objectPath.Split('.')[0];
        return _virt.TryGetValue(p, out var key) ? key : p.StartsWith("/Game/") ? "acr/Content/" + p["/Game/".Length..] + ".uasset" : p + ".uasset";
    }

    T LoadObject<T>(string objectPath) where T : class
    {
        var p = objectPath.Split('.')[0];
        var key = FileOf(p);
        if (!_p.Files.ContainsKey(key)) return null;
        var ex = _p.LoadPackage(key).GetExports().OfType<T>().ToList();
        var name = p.Split('/').Last();
        return ex.FirstOrDefault(e => (e as CUE4Parse.UE4.Assets.Exports.UObject)?.Name == name) ?? ex.FirstOrDefault();
    }

    JArray Exports(string objectPath) =>
        JArray.Parse(JsonConvert.SerializeObject(_p.LoadPackage(FileOf(objectPath)).GetExports()));

    static string Ref(JToken v)
    {
        if (v is JObject o && o["ObjectPath"] != null)
        {
            var p = (string)o["ObjectPath"];
            var i = p.LastIndexOf('.');
            return i > 0 && p[(i + 1)..].All(char.IsDigit) ? p[..i] : p;
        }
        return null;
    }

    // ------------------------------------------------------------------ blueprint components
    sealed class Comp
    {
        public string Name, Type, Mesh, Parent, Socket;
        public double[] Loc = [0, 0, 0], Rot = [0, 0, 0], Scale = [1, 1, 1];
        public bool Visible = true, HiddenInGame, MainPass = true;
        public List<string> Overrides = [];
    }

    static (Dictionary<string, (string parent, string socket)> nodes, Dictionary<string, (string type, JObject props)> tmpl,
            Dictionary<string, (string type, JObject props)> native) LoadBc(JArray d)
    {
        var nodes = new Dictionary<string, (string, string)>();
        var tmpl = new Dictionary<string, (string, JObject)>();
        var native = new Dictionary<string, (string, JObject)>();
        foreach (JObject e in d)
        {
            var t = (string)e["Type"]; var n = (string)e["Name"] ?? ""; var p = e["Properties"] as JObject ?? new JObject();
            if (t == "SCS_Node")
                nodes[(string)p["InternalVariableName"]] = ((string)p["ParentComponentOrVariableName"], (string)p["AttachToName"]);
            else if (n.EndsWith("_GEN_VARIABLE"))
                tmpl[n[..^"_GEN_VARIABLE".Length]] = (t, p);
            else if (t != null && t.EndsWith("Component") && e["Outer"] != null && e["Outer"].ToString(Formatting.None).Contains("Default__"))
                native[n] = (t, p);
        }
        foreach (JObject e in d)
        {
            if ((string)e["Type"] != "SCS_Node") continue;
            var p = (JObject)e["Properties"]; var me = (string)p["InternalVariableName"];
            foreach (var c in p["ChildNodes"] as JArray ?? [])
            {
                var cn = ((string)c["ObjectName"] ?? "").Split(':').Last().TrimEnd('\'').Split('.').Last();
                foreach (JObject e2 in d)
                    if ((string)e2["Type"] == "SCS_Node" && (string)e2["Name"] == cn)
                    {
                        var v = (string)e2["Properties"]["InternalVariableName"];
                        if (v != null && nodes.TryGetValue(v, out var nd) && string.IsNullOrEmpty(nd.Item1)) nodes[v] = (me, nd.Item2);
                    }
            }
        }
        return (nodes, tmpl, native);
    }

    static Comp MakeComp(string name, string typ, JObject t)
    {
        var c = new Comp { Name = name, Type = typ };
        c.Mesh = Ref(t["StaticMesh"]) ?? Ref(t["SkeletalMeshAsset"]) ?? Ref(t["SkeletalMesh"]) ?? Ref(t["SkinnedAsset"]);
        if (t["RelativeLocation"] is JObject rl) c.Loc = [(double?)rl["X"] ?? 0, (double?)rl["Y"] ?? 0, (double?)rl["Z"] ?? 0];
        if (t["RelativeRotation"] is JObject rr) c.Rot = [(double?)rr["Pitch"] ?? 0, (double?)rr["Yaw"] ?? 0, (double?)rr["Roll"] ?? 0];
        if (t["RelativeScale3D"] is JObject rs) c.Scale = [(double?)rs["X"] ?? 1, (double?)rs["Y"] ?? 1, (double?)rs["Z"] ?? 1];
        c.Visible = (bool?)t["bVisible"] ?? true;
        c.HiddenInGame = (bool?)t["bHiddenInGame"] ?? false;
        c.MainPass = (bool?)t["bRenderInMainPass"] ?? true;
        foreach (var m in t["OverrideMaterials"] as JArray ?? []) c.Overrides.Add(m.Type == JTokenType.Null ? null : Ref(m));
        return c;
    }

    static List<Comp> Resolve(JArray bc, JArray baseBc)
    {
        var (cn, ct, cnat) = LoadBc(bc);
        var (pn, pt, pnat) = baseBc != null ? LoadBc(baseBc) : ([], [], []);
        var outp = new List<Comp>();
        foreach (var name in cnat.Keys.Union(pnat.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            var t = new JObject();
            if (pnat.TryGetValue(name, out var pv)) t.Merge(pv.props.DeepClone(), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            if (cnat.TryGetValue(name, out var cv)) foreach (var kv in cv.props) t[kv.Key] = kv.Value.DeepClone();
            var typ = cnat.TryGetValue(name, out var a) ? a.type : pnat[name].type;
            if (!typ.Contains("Mesh")) continue;
            var c = MakeComp(name, typ, t);
            if (t["AttachParent"] is JObject ap) c.Parent = ((string)ap["ObjectName"]).Split(':').Last().TrimEnd('\'');
            c.Socket = (string)t["AttachSocketName"];
            outp.Add(c);
        }
        foreach (var name in cn.Keys.Union(pn.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            var node = cn.TryGetValue(name, out var nn) ? nn : pn[name];
            var t = new JObject();
            if (pt.TryGetValue(name, out var pv)) foreach (var kv in pv.props) t[kv.Key] = kv.Value.DeepClone();
            if (ct.TryGetValue(name, out var cv)) foreach (var kv in cv.props) t[kv.Key] = kv.Value.DeepClone();
            var typ = ct.TryGetValue(name, out var a) ? a.type : pt.TryGetValue(name, out var b) ? b.type : null;
            if (typ == null || (!typ.Contains("Mesh") && typ != "SceneComponent")) continue;
            var c = MakeComp(name, typ, t);
            c.Parent = node.parent; c.Socket = node.socket;
            outp.Add(c);
        }
        return outp;
    }

    // ------------------------------------------------------------------ UE transforms (CarStudio2 cs_data.py)
    static double[] RotQ(double pitch, double yaw, double roll)
    {
        double p = pitch * Math.PI / 360, y = yaw * Math.PI / 360, r = roll * Math.PI / 360;
        double sp = Math.Sin(p), cp = Math.Cos(p), sy = Math.Sin(y), cy = Math.Cos(y), sr = Math.Sin(r), cr = Math.Cos(r);
        return [cr * sp * sy - sr * cp * cy, -cr * sp * cy - sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy];
    }

    static double[,] Trs(double[] l, double[] q, double[] s)
    {
        double x = q[0], y = q[1], z = q[2], w = q[3];
        double[,] r = { { 1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y) },
                        { 2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x) },
                        { 2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y) } };
        var m = new double[4, 4];
        for (int i = 0; i < 3; i++) { for (int j = 0; j < 3; j++) m[i, j] = r[i, j] * s[j]; m[i, 3] = l[i]; }
        m[3, 3] = 1;
        return m;
    }

    static double[,] Eye() { var m = new double[4, 4]; for (int i = 0; i < 4; i++) m[i, i] = 1; return m; }

    static double[,] Mul(double[,] a, double[,] b)
    {
        var m = new double[4, 4];
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) { double s = 0; for (int k = 0; k < 4; k++) s += a[i, k] * b[k, j]; m[i, j] = s; }
        return m;
    }

    static (double[] l, double[] q, double[] s) Decompose(double[,] m)
    {
        var s = new double[3]; var r = new double[3, 3];
        for (int j = 0; j < 3; j++) { s[j] = Math.Sqrt(m[0, j] * m[0, j] + m[1, j] * m[1, j] + m[2, j] * m[2, j]); for (int i = 0; i < 3; i++) r[i, j] = m[i, j] / s[j]; }
        var det = r[0, 0] * (r[1, 1] * r[2, 2] - r[1, 2] * r[2, 1]) - r[0, 1] * (r[1, 0] * r[2, 2] - r[1, 2] * r[2, 0]) + r[0, 2] * (r[1, 0] * r[2, 1] - r[1, 1] * r[2, 0]);
        if (det < 0) { s[0] = -s[0]; for (int i = 0; i < 3; i++) r[i, 0] = -r[i, 0]; }
        double[] q;
        var t = r[0, 0] + r[1, 1] + r[2, 2];
        if (t > 0)
        {
            var k = Math.Sqrt(t + 1) * 2;
            q = [(r[2, 1] - r[1, 2]) / k, (r[0, 2] - r[2, 0]) / k, (r[1, 0] - r[0, 1]) / k, 0.25 * k];
        }
        else
        {
            int i = r[0, 0] >= r[1, 1] && r[0, 0] >= r[2, 2] ? 0 : r[1, 1] >= r[2, 2] ? 1 : 2;
            int j = (i + 1) % 3, kk = (i + 2) % 3;
            var k = Math.Sqrt(1 + r[i, i] - r[j, j] - r[kk, kk]) * 2;
            q = new double[4];
            q[i] = 0.25 * k; q[j] = (r[j, i] + r[i, j]) / k; q[kk] = (r[kk, i] + r[i, kk]) / k; q[3] = (r[kk, j] - r[j, kk]) / k;
        }
        return ([m[0, 3], m[1, 3], m[2, 3]], q, s);
    }

    static double[] QMul(double[] a, double[] b)
    {
        double x1 = a[0], y1 = a[1], z1 = a[2], w1 = a[3], x2 = b[0], y2 = b[1], z2 = b[2], w2 = b[3];
        return [w1 * x2 + x1 * w2 + y1 * z2 - z1 * y2, w1 * y2 - x1 * z2 + y1 * w2 + z1 * x2, w1 * z2 + x1 * y2 - y1 * x2 + z1 * w2, w1 * w2 - x1 * x2 - y1 * y2 - z1 * z2];
    }

    static double[] QRot(double[] q, double[] v)
    {
        var r = QMul(QMul(q, [v[0], v[1], v[2], 0]), [-q[0], -q[1], -q[2], q[3]]);
        return [r[0], r[1], r[2]];
    }

    // bones and sockets of a skeletal mesh in component space
    readonly Dictionary<string, Dictionary<string, (double[] l, double[] q)>> _sockets = new(StringComparer.OrdinalIgnoreCase);

    Dictionary<string, (double[] l, double[] q)> SocketsOf(string mesh)
    {
        if (_sockets.TryGetValue(mesh, out var have)) return have;
        var x = new Dictionary<string, (double[] l, double[] q)>(StringComparer.OrdinalIgnoreCase);
        _sockets[mesh] = x;
        if (mesh == null) return x;
        USkeletalMesh sk;
        try { sk = _p.LoadPackage(FileOf(mesh)).GetExports().OfType<USkeletalMesh>().FirstOrDefault(); }
        catch { return x; }
        if (sk == null) return x;
        var rs = sk.ReferenceSkeleton;
        var w = new List<(double[] q, double[] l)>();
        for (int i = 0; i < rs.FinalRefBoneInfo.Length; i++)
        {
            var b = rs.FinalRefBoneInfo[i]; var pose = rs.FinalRefBonePose[i];
            double[] q = [pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W];
            double[] l = [pose.Translation.X, pose.Translation.Y, pose.Translation.Z];
            if (b.ParentIndex < 0) w.Add((q, l));
            else { var (pq, pl) = w[b.ParentIndex]; var rl = QRot(pq, l); w.Add((QMul(pq, q), [pl[0] + rl[0], pl[1] + rl[1], pl[2] + rl[2]])); }
            x[b.Name.Text] = (w[i].l, w[i].q);
        }
        void Add(USkeletalMeshSocket s)
        {
            if (!x.TryGetValue(s.BoneName.Text, out var bone) || x.ContainsKey(s.SocketName.Text)) return;
            var sq = RotQ(s.RelativeRotation.Pitch, s.RelativeRotation.Yaw, s.RelativeRotation.Roll);
            var rl = QRot(bone.q, [s.RelativeLocation.X, s.RelativeLocation.Y, s.RelativeLocation.Z]);
            x[s.SocketName.Text] = ([bone.l[0] + rl[0], bone.l[1] + rl[1], bone.l[2] + rl[2]], QMul(bone.q, sq));
        }
        foreach (var s in sk.Sockets ?? []) if (s.TryLoad<USkeletalMeshSocket>(out var so)) Add(so);
        if (sk.Skeleton != null && sk.Skeleton.TryLoad<CUE4Parse.UE4.Assets.Exports.Animation.USkeleton>(out var skel))
            foreach (var s in skel.Sockets ?? []) if (s.TryLoad<USkeletalMeshSocket>(out var so)) Add(so);
        return x;
    }

    // ------------------------------------------------------------------ textures
    static string Id(string path) => path.Split('.')[0].Replace("/Game/", "").TrimStart('/').Replace('/', '~');

    string Png(string texPath)
    {
        if (string.IsNullOrEmpty(texPath)) return null;
        if (texPath.StartsWith(UserTex)) return UserPng(texPath[UserTex.Length..]);
        var key = texPath.Split('.')[0];
        lock (_pngs) if (_pngs.TryGetValue(key, out var have)) return have;
        string file = null;
        try
        {
            if (LoadObject<UTexture2D>(key) is { } t)
            {
                lock (_pngs) _srgb[key] = t.SRGB;
                file = Path.Combine(_texDir, Id(key) + ".png");
                if (!File.Exists(file)) WritePng(t, file);
            }
            else Warn("texture not found: " + key);
        }
        catch (Exception e) { Warn($"texture failed: {key}: {e.Message}"); file = null; }
        file = file?.Replace('\\', '/');
        lock (_pngs) _pngs[key] = file;
        return file;
    }

    void Warn(string s) { lock (_warn) _warn.Add(s); }

    // PngWriter, not CUE4Parse's own PNG encoder: that one took 32 of the 35 s of a car's textures (2026-12-15)
    static void WritePng(UTexture2D t, string file)
    {
        CTexture d = null;
        try { d = t.Decode(16384); }
        catch (Exception e) when (e.Message.Contains("Detex")) { }   // BC7 etc. need the Detex dll: decode here
        if (d == null) { var (rgba, w, h) = DecodeBc(t); PngWriter.Write(file, rgba, w, h); }
        else if (d.PixelFormat.ToString() is "PF_R8G8B8A8" or "PF_B8G8R8A8" && d.Data.Length == d.Width * d.Height * 4)
            PngWriter.Write(file, d.PixelFormat.ToString() == "PF_B8G8R8A8" ? PngWriter.BgraToRgba(d.Data) : d.Data, d.Width, d.Height);
        else File.WriteAllBytes(file, d.Encode(ETextureFormat.Png, false, out _));
    }

    /// <summary>Makes the textures the materials will ask for, several at once; <see cref="Png"/> then finds them made.</summary>
    void MakePngs(IEnumerable<Mi> mis, CancellationToken ct)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mi in mis)
        {
            if (_studio["masters"]![mi.Root] is not JObject m) continue;
            foreach (var kv in (JObject)m["textures"]) if ((string)kv.Value["game"] is { Length: > 0 } g) wanted.Add(g.Split('.')[0]);
            var known = m["def_textures"].Select(x => (string)x).ToHashSet();
            foreach (var (k, g) in mi.Textures)
                if (known.Contains(k) && !string.IsNullOrEmpty(g)) wanted.Add(g.StartsWith(UserTex) ? g : g.Split('.')[0]);
        }
        // a 4096 texture takes up to about 200 MB while it is made: fewer at once on a PC with little memory
        var memory = (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30);
        var at = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Math.Min(Environment.ProcessorCount, memory / 2), 1, 12) };
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(wanted.ToList(), System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering),
            at, t => { Png(t); _log("texture " + t.Split('/').Last()); });
    }

    static (byte[] rgba, int w, int h) DecodeBc(UTexture2D tex)
    {
        var mip = tex.GetFirstMip() ?? throw new InvalidDataException("texture has no mips");
        var data = mip.BulkData?.Data ?? throw new InvalidDataException("texture has no pixel data");
        int w = mip.SizeX, h = mip.SizeY;
        var fmt = tex.Format.ToString();
        if (fmt == "PF_B8G8R8A8")
        {
            var o = data[..(w * h * 4)];
            for (int i = 0; i < o.Length; i += 4) (o[i], o[i + 2]) = (o[i + 2], o[i]);
            return (o, w, h);
        }
        if (fmt == "PF_R8G8B8A8") return (data[..(w * h * 4)], w, h);
        var bc = fmt switch
        {
            "PF_DXT1" => BCnEncoder.Shared.CompressionFormat.Bc1,
            "PF_DXT5" => BCnEncoder.Shared.CompressionFormat.Bc3,
            "PF_BC4" => BCnEncoder.Shared.CompressionFormat.Bc4,
            "PF_BC5" => BCnEncoder.Shared.CompressionFormat.Bc5,
            "PF_BC7" => BCnEncoder.Shared.CompressionFormat.Bc7,
            _ => throw new NotSupportedException($"pixel format {fmt}"),
        };
        return (DecodeBc(data, w, h, bc), w, h);
    }

    static byte[] DecodeBc(byte[] data, int w, int h, BCnEncoder.Shared.CompressionFormat bc)
    {
        var px = new BCnEncoder.Decoder.BcDecoder().DecodeRaw(data, w, h, bc);
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i++) { rgba[i * 4] = px[i].r; rgba[i * 4 + 1] = px[i].g; rgba[i * 4 + 2] = px[i].b; rgba[i * 4 + 3] = px[i].a; }
        return rgba;
    }

    // ------------------------------------------------------------------ material instances (cs_data merged + cs_masters MI step)
    sealed class Mi
    {
        public string Path, Root;
        public Dictionary<string, double> Scalars = [];
        public Dictionary<string, double[]> Vectors = [];
        public Dictionary<string, string> Textures = [];
        public Dictionary<string, bool> Switches = [];
        public List<JObject> Overrides = [];   // child first
        public JObject RootProps;
    }

    readonly Dictionary<string, Mi> _mis = new(StringComparer.OrdinalIgnoreCase);

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<JObject>> _rootProps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads the instances side by side; <see cref="LoadMi"/> then finds them read.</summary>
    void ReadMis(IEnumerable<string> paths, CancellationToken ct)
    {
        FileOf("/Game/x");   // the path table, made once before the threads read it
        Parallel.ForEach(paths.Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), new ParallelOptions { CancellationToken = ct }, p => LoadMi(p));
    }

    Mi LoadMi(string path)
    {
        lock (_mis) if (_mis.TryGetValue(path, out var have)) return have;
        Mi mi = null;
        try
        {
            if (LoadObject<UMaterialInterface>(path) is { } cur0)
            {
                mi = new Mi { Path = path };
                UMaterialInterface cur = cur0;
                for (int depth = 0; cur != null && depth < 12; depth++)
                {
                    if (cur is UMaterialInstanceConstant c)
                    {
                        foreach (var v in c.ScalarParameterValues ?? []) mi.Scalars.TryAdd(v.ParameterInfo.Name.Text, v.ParameterValue);
                        foreach (var v in c.VectorParameterValues ?? [])
                        { var col = v.ParameterValue.Value; mi.Vectors.TryAdd(v.ParameterInfo.Name.Text, [col.R, col.G, col.B, col.A]); }
                        foreach (var v in c.TextureParameterValues ?? [])
                            if (v.ParameterValue.TryLoad<UTexture>(out var t)) mi.Textures.TryAdd(v.ParameterInfo.Name.Text, t.GetPathName().Split('.')[0]);
                        var js = JObject.Parse(JsonConvert.SerializeObject(c));
                        if (js.SelectToken("Properties.BasePropertyOverrides") is JObject bo) mi.Overrides.Add(bo);
                        foreach (var s in js.SelectToken("Properties.StaticParametersRuntime.StaticSwitchParameters") as JArray ?? [])
                        {
                            var n = (string)s.SelectToken("ParameterInfo.Name");
                            if (n != null) mi.Switches.TryAdd(n, (bool?)s["Value"] ?? false);
                        }
                        if (c.Parent == null || !c.Parent.TryLoad<UMaterialInterface>(out var par)) { Warn("MI parent unresolved: " + path); break; }
                        cur = par;
                    }
                    else
                    {
                        mi.Root = cur.Name;
                        if (cur is UMaterial)
                        {
                            // a master is slow to write out and most instances share a few: once each
                            var root = cur;
                            mi.RootProps = _rootProps.GetOrAdd(cur.GetPathName(), _ => new(() => JObject.Parse(JsonConvert.SerializeObject(root)).SelectToken("Properties") as JObject)).Value;
                        }
                        break;
                    }
                }
            }
            else Warn("MI not found: " + path);
        }
        catch (Exception e) { Warn($"MI failed: {path}: {e.Message}"); mi = null; }
        lock (_mis) _mis[path] = mi;
        return mi;
    }

    // ------------------------------------------------------------------ a livery of the player's own
    // The game's DA_<Car>_UserLivery names, per slot, a "<MI>_UserLivery" instance that reads stand-in textures
    // (T_UserLiveryDBG_*): the player's files take their place, and livery.json the base and clear coat values. The
    // instance's own values are the car's default livery's, which the game keeps for what livery.json doesn't give
    // (LiveryTemplates\README.pdf), and a roughness, metallic or coat mask file that isn't there leaves its stand-in:
    // roughness 0, metallic 0, full clear coat over the base coat.
    const string UserTex = "user:", UserTexDbg = "T_UserLiveryDBG_";

    static string UserFile(string dir, string name) => Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));

    string UserPng(string dds)
    {
        lock (_pngs) if (_pngs.TryGetValue(dds, out var have)) return have;
        string file = null;
        try
        {
            var (rgba, w, h) = ReadDds(File.ReadAllBytes(dds));
            file = Path.Combine(_texDir, "user~" + Path.GetFileNameWithoutExtension(dds).ToLowerInvariant() + ".png").Replace('\\', '/');
            PngWriter.Write(file, rgba, w, h);
        }
        catch (Exception e) { Warn($"{Path.GetFileName(dds)}: {e.Message}"); file = null; }
        lock (_pngs) _pngs[dds] = file;
        return file;
    }

    /// <summary>The first mip of a DDS the game reads as a livery (BC1, BC3, BC4, BC5, BC7).</summary>
    static (byte[] rgba, int w, int h) ReadDds(byte[] b)
    {
        if (b.Length < 128 || BitConverter.ToUInt32(b, 0) != 0x20534444) throw new InvalidDataException("not a DDS file");
        int h = BitConverter.ToInt32(b, 12), w = BitConverter.ToInt32(b, 16), at = 128;
        var cc = System.Text.Encoding.ASCII.GetString(b, 84, 4);
        if (cc == "DX10")
        {
            if (b.Length < 148) throw new InvalidDataException("the file is cut short");
            at = 148;
            cc = BitConverter.ToInt32(b, 128) switch { 71 or 72 => "DXT1", 77 or 78 => "DXT5", 80 => "BC4U", 83 => "BC5U", 98 or 99 => "BC7", var d => "DXGI " + d };
        }
        var (fmt, block) = cc switch
        {
            "DXT1" => (BCnEncoder.Shared.CompressionFormat.Bc1, 8),
            "DXT5" => (BCnEncoder.Shared.CompressionFormat.Bc3, 16),
            "BC4U" or "ATI1" => (BCnEncoder.Shared.CompressionFormat.Bc4, 8),
            "BC5U" or "ATI2" => (BCnEncoder.Shared.CompressionFormat.Bc5, 16),
            "BC7" => (BCnEncoder.Shared.CompressionFormat.Bc7, 16),
            _ => throw new NotSupportedException("compression not supported: " + cc),
        };
        if (w is <= 0 or > 16384 || h is <= 0 or > 16384) throw new InvalidDataException($"size {w}x{h}");
        long size = (long)((w + 3) / 4) * ((h + 3) / 4) * block;
        if (b.Length < at + size) throw new InvalidDataException("the file is cut short");
        return (DecodeBc(b.AsSpan(at, (int)size).ToArray(), w, h, fmt), w, h);
    }

    /// <summary>Most metallic a player livery's default base coat is drawn. Several cars' is fully metallic (Alpine A110):
    /// bright under the game's sky, nearly black in the dark studio. The user picked 0.1 against a game screenshot
    /// (2026-12-15); a value in livery.json is drawn as it is.</summary>
    const double StudioBaseMetallic = 0.1;

    /// <summary>Writes the player's livery into a "_UserLivery" instance (kept under its own path in <see cref="_mis"/>).</summary>
    /// <param name="body">Car paint, not rims: the default base coat is held to <see cref="StudioBaseMetallic"/>.</param>
    void UserMi(string path, string defaultMi, string dir, JObject json, bool body)
    {
        if (LoadMi(path) is not { } mi) return;
        var def = defaultMi != null ? LoadMi(defaultMi) : null;
        var name = path.Split('/').Last();
        var window = name.Contains("Window", StringComparison.OrdinalIgnoreCase);
        foreach (var (k, t) in mi.Textures.ToList())
        {
            var i = t.IndexOf(UserTexDbg, StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            var kind = t[(i + UserTexDbg.Length)..].ToLowerInvariant();
            var file = UserFile(dir, window ? "window_livery_albedo.dds" : kind switch
            {
                "roughness" => "body_livery_roughness.dds", "metallic" => "body_livery_metallic.dds",
                "coatmask" => "body_livery_coat_mask.dds", _ => "body_livery_albedo.dds",
            });
            if (file != null) { mi.Textures[k] = UserTex + file; _srgb[UserTex + file] = kind == "albedo"; }
            else if (!window && kind != "albedo") continue;
            else if (def != null && def.Textures.TryGetValue(k, out var dt)) mi.Textures[k] = dt;
            else mi.Textures.Remove(k);
        }
        void Value(string key, string param) { if (json[key] is JValue { Type: JTokenType.Integer or JTokenType.Float } v) mi.Scalars[param] = (double)v; }
        if (body && mi.Scalars.TryGetValue("VehicleBaseCoat_Metallic", out var metal) && metal > StudioBaseMetallic)
            mi.Scalars["VehicleBaseCoat_Metallic"] = StudioBaseMetallic;
        Value("BaseCoat_Roughness", "VehicleBaseCoat_Roughness");
        Value("BaseCoat_Metallic", "VehicleBaseCoat_Metallic");
        Value("ClearCoat_Roughness", "VehicleClearCoat_Roughness");
        Value("ClearCoat_Blend", "VehicleClearCoat_Blend");
        if (window)
        {
            Value("WindowLivery_Roughness", "Roughness");
            // the windscreen's is laid out for the names the game writes at run time (a blank sheet here), over the player's banner
            if (mi.Textures.TryGetValue("AlbedoTexture", out var banner) && banner.StartsWith(UserTex, StringComparison.Ordinal)) mi.Switches["EnableProjection"] = false;
        }
        if (json["BaseCoat_AlbedoColor"] is JObject c)
            mi.Vectors["VehicleBaseCoat_AlbedoColor"] = [(double?)c["r"] ?? 0, (double?)c["g"] ?? 0, (double?)c["b"] ?? 0, 1];
    }

    readonly HashSet<string> _userDone = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The instance a material instance was made from.</summary>
    string ParentOf(string mi) => LoadObject<UMaterialInstanceConstant>(mi)?.Parent is { } p && p.TryLoad<UMaterialInterface>(out var par) ? par.GetPathName().Split('.')[0] : null;

    JObject UserJson(string dir)
    {
        if (UserFile(dir, "livery.json") is not { } f) return [];
        try { return JObject.Parse(File.ReadAllText(f)); }
        catch (Exception e) { _warn.Add("livery.json: " + e.Message); return []; }
    }

    // a float32 game value as the json dumps hold it (shortest round trip), so 0.33f compares equal to 0.33
    static double F(double v) => double.Parse(((float)v).ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    static string Hn(string k) => Regex.Replace(k, @"\W", "_");

    static string PyFloat(double v)
    {
        // Python str(float) of a float32 value as the json dumps hold it ("0.33", "1.0", "0.2")
        var f = (float)v;
        var s = f.ToString("R", CultureInfo.InvariantCulture);
        if (!s.Contains('.') && !s.Contains('E')) s += ".0";
        return s;
    }

    static string VariantName(string root, SortedDictionary<string, object> ov) =>
        "MIV_" + root + "__" + string.Join("_", ov.Select(kv => kv.Key + (kv.Value is double d ? PyFloat(d) : kv.Value is bool b ? (b ? "True" : "False") : kv.Value.ToString()).Replace(".", "p")));

    JObject JobMaterial(Mi mi)
    {
        var M = (JObject)_studio["masters"]![mi.Root];
        if (M == null) { _warn.Add($"no Car Studio master for {mi.Root} ({mi.Path})"); return null; }
        var sd = (JObject)M["scalar_defaults"]; var vd = (JObject)M["vector_defaults"];
        var defScalars = M["def_scalars"].Select(x => (string)x).ToHashSet();
        var defVectors = M["def_vectors"].Select(x => (string)x).ToHashSet();
        var defTex = M["def_textures"].Select(x => (string)x).ToHashSet();
        var swUsed = M["def_switches_used"].Select(x => (string)x).ToHashSet();
        var swDef = (JObject)M["def_switches"];
        var hl = (JObject)M["hlsl_names"];
        string H(string k) => (string)hl[k] ?? Hn(k);

        var sc = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var ve = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
        var tx = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in mi.Scalars)
            if (defScalars.Contains(k) && sd[k] != null && (double)sd[k] != F(v)) sc[k] = F(v);
        foreach (var (k, v) in mi.Switches)
            if (swUsed.Contains(k) && sd[k] != null && (v ? 1.0 : 0.0) != (double)sd[k]) sc[k] = v ? 1 : 0;
        foreach (var (k, v) in mi.Vectors)
            if (defVectors.Contains(k) && vd[k] is JArray dv && !dv.Select(x => (double)x).SequenceEqual(v.Select(F)))
                ve[k] = v.Select(F).ToArray();
        // the master's own game-texture defaults: the packaged masters hold a white stand-in, the job gives the real one
        foreach (var kv in (JObject)M["textures"])
            if (kv.Value["game"] != null) { var png = Png((string)kv.Value["game"]); if (png != null) tx[kv.Key] = png; }
        foreach (var (k, g) in mi.Textures)
        {
            if (!defTex.Contains(k)) continue;
            var png = Png(g);
            var has = png != null ? 1.0 : 0.0;
            if (png != null)
            {
                tx[k] = png;
                var srgb = _srgb.TryGetValue(g, out var s) && s ? 1.0 : 0.0;
                if (sd[H(k) + "_sRGB"] == null || srgb != (double)sd[H(k) + "_sRGB"]) sc[H(k) + "_sRGB"] = srgb;
            }
            if (sd[H(k) + "_Has"] == null || has != (double)sd[H(k) + "_Has"]) sc[H(k) + "_Has"] = has;
        }

        // base property overrides (masters/*.py resolve() hooks as data)
        bool W(string k) => mi.Switches.TryGetValue(k, out var v) ? v : swUsed.Contains(k) && (bool?)swDef[k] == true;
        double Clip()
        {
            foreach (var o in mi.Overrides)
                if ((bool?)o["bOverride_OpacityMaskClipValue"] == true) return (double)o["OpacityMaskClipValue"];
            return (double?)mi.RootProps?["OpacityMaskClipValue"] ?? 0.3333;
        }
        string Rule(JToken r)
        {
            bool ok = true;
            if (r["all"] is JArray all) ok &= all.All(x => W((string)x));
            if (r["any"] is JArray any) ok &= any.Any(x => W((string)x));
            if (r["tex"] != null) ok &= mi.Textures.TryGetValue((string)r["tex"], out var t) && Png(t) != null;
            return ok ? (string)r["then"] : (string)r["else"];
        }
        var ov = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var res = (JObject)M["resolve"];
        if (res["shading"] != null) { var v = Rule(res["shading"]); if (v != null && v != (string)M["shading"]) ov["shading"] = v; }
        if (res["blend"] != null) { var v = Rule(res["blend"]); if (v != null && v != (string)M["blend"]) ov["blend"] = v; }
        if ((bool?)res["clip"] == true) { var c = Math.Round((float)Clip(), 4); if (Math.Abs(c - 0.3333) > 1e-6) ov["clip"] = c; }

        var parent = (string)M["asset"];
        if (ov.Count > 0)
        {
            var vn = VariantName(mi.Root, ov);
            if (_studio["variants"].Any(x => (string)x == vn)) parent = "/Game/CarStudioRT/Variants/" + vn;
            else _warn.Add($"no packaged variant {vn} ({mi.Path}): master used");
        }
        var blend = ov.TryGetValue("blend", out var bl) ? (string)bl : (string)M["blend"];
        return new JObject
        {
            ["root"] = mi.Root,
            ["parent"] = parent + "." + parent.Split('/').Last(),
            ["scalars"] = JObject.FromObject(sc),
            ["vectors"] = JObject.FromObject(ve),
            ["textures"] = JObject.FromObject(tx),
            ["translucent"] = blend is "Translucent" or "Additive",
        };
    }

    // ------------------------------------------------------------------ run
    public async Task<string> RunAsync(CancellationToken ct = default)
    {
        // closed on a failure or a cancel too: the mods' folders couldn't be moved otherwise
        try { return await ExportAsync(ct); }
        finally { _p?.Dispose(); _handles.Dispose(); }
    }

    async Task<string> ExportAsync(CancellationToken ct)
    {
        _studio = JObject.Parse(File.ReadAllText(_o.StudioData));
        Directory.CreateDirectory(_o.OutDir);
        _texDir = Path.Combine(_o.OutDir, "textures"); Directory.CreateDirectory(_texDir);
        _meshDir = Path.Combine(_o.OutDir, "gltf");
        Mount();
        _log($"mounted {_p.Files.Count} files");

        string FindBc() => _p.Files.Keys.FirstOrDefault(k => k.EndsWith("/BC_" + _o.Car + ".uasset", StringComparison.OrdinalIgnoreCase))
                    // the folder and the blueprint of a car can differ: AlfaRomeoGiuliaGTA1300Junior/BC_AlfaRomeoGiuliaGTAJunior1300
                    ?? _p.Files.Keys.Where(k => k.Contains("/Data/Vehicles/" + _o.Car + "/BC_", StringComparison.OrdinalIgnoreCase)
                                                && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k.Length).FirstOrDefault();
        var bcKey = FindBc();
        // the pak that lists the car in the menu doesn't always hold it (a bundle's catalogue): the mod that does
        if (bcKey == null && (Bring((names, _) => names.Any(n => n.EndsWith("/BC_" + _o.Car, StringComparison.OrdinalIgnoreCase)))
                              || Bring((names, _) => names.Any(n => n.Contains("/Data/Vehicles/" + _o.Car + "/BC_", StringComparison.OrdinalIgnoreCase)))))
            bcKey = FindBc();
        // a car kept outside Data/Vehicles (JJ SimLab's Evo: /Game/JJSEvo/Evo8/Full/BC_Evo8_Full): the blueprint its DT_Cars row names
        if (bcKey == null && BlueprintFromTables() is { } bp)
        {
            if (!_p.Files.ContainsKey(FileOf(bp))) Bring((names, _) => names.Contains(bp));
            if (_p.Files.ContainsKey(FileOf(bp))) bcKey = FileOf(bp);
        }
        if (bcKey == null) throw new FileNotFoundException(AcrLauncher.Core.L.T("This car's files aren't in any of your mods."));
        BringImports(bcKey, ct);
        _name = Path.GetFileNameWithoutExtension(bcKey)["BC_".Length..];
        var baseKey = _p.Files.Keys.FirstOrDefault(k => k.EndsWith("/Data/Vehicles/Common/BC_CarAvatar.uasset", StringComparison.OrdinalIgnoreCase));
        var bc = JArray.Parse(JsonConvert.SerializeObject(_p.LoadPackage(bcKey).GetExports()));
        var baseBc = baseKey != null ? JArray.Parse(JsonConvert.SerializeObject(_p.LoadPackage(baseKey).GetExports())) : null;
        var comps = Resolve(bc, baseBc);
        var byName = comps.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First());
        _log($"{bcKey}: {comps.Count} components");

        // vehicle folder: the most used /Game/Vehicles/<group>/<car> of its meshes; standard livery: its non-user DAs
        var folder = comps.Where(c => c.Mesh != null && c.Mesh.StartsWith("/Game/Vehicles/"))
            .GroupBy(c => string.Join('/', c.Mesh.Split('/').Take(5))).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var livery = new Dictionary<(string, string), string>();
        var livKeys = new List<string>();
        var fromTable = LiveryFromTables(_o.LiveryRow);
        if (fromTable != null && !_p.Files.ContainsKey(FileOf(fromTable))) Bring((names, _) => names.Contains(fromTable.Split('.')[0]));
        if (_o.LiveryRow != null && (fromTable == null || !_p.Files.ContainsKey(FileOf(fromTable))))
            throw new InvalidOperationException($"Livery {_o.LiveryRow} was not found in the game's files.");
        if (fromTable != null && _p.Files.ContainsKey(FileOf(fromTable))) livKeys.Add(FileOf(fromTable));
        else if (folder != null)
        {
            // no table names it: the first standard livery DA of the car's folder
            var livDir = "acr/Content/" + folder["/Game/".Length..] + "/Liveries/";
            livKeys.AddRange(_p.Files.Keys.Where(k => k.StartsWith(livDir, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(k).StartsWith("DA_", StringComparison.OrdinalIgnoreCase)
                                                    && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && !k.Contains("userlivery", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k).Take(1));
            if (fromTable != null) _warn.Add($"livery {fromTable} not found: {livKeys.FirstOrDefault() ?? "none"} used");
        }
        {
            foreach (var k in livKeys)
            {
                BringImports(k, ct);
                var d = JArray.Parse(JsonConvert.SerializeObject(_p.LoadPackage(k).GetExports()))[0]["Properties"];
                foreach (var comp in d.SelectToken("Generated.Components") as JArray ?? [])
                    foreach (var s in comp.SelectToken("Value.Slots") as JArray ?? [])
                        if (s["Value"] is JObject v && v["ObjectPath"] != null)
                            livery[((string)comp["Key"], (string)s["Key"])] = ((string)v["ObjectPath"]).Substring(0, ((string)v["ObjectPath"]).LastIndexOf('.'));
                _log("livery " + k);
            }
        }
        var userRims = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // rim MI -> its _UserLivery one
        var userRimRows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // rim (its Rims row, also its folder's name) -> the same
        if (_o.UserLivery != null)
        {
            if (!_p.Files.Keys.Any(k => k.EndsWith("/Liveries/DA_" + _name + "_UserLivery.uasset", StringComparison.OrdinalIgnoreCase)))
                Bring((names, _) => names.Any(n => n.EndsWith("/Liveries/DA_" + _name + "_UserLivery", StringComparison.OrdinalIgnoreCase)));
            var key = _p.Files.Keys.FirstOrDefault(k => k.EndsWith("/Liveries/DA_" + _name + "_UserLivery.uasset", StringComparison.OrdinalIgnoreCase))
                      ?? (folder == null ? null : _p.Files.Keys.FirstOrDefault(k => k.StartsWith("acr/Content/" + folder["/Game/".Length..] + "/Liveries/", StringComparison.OrdinalIgnoreCase)
                                                                                    && k.EndsWith("_UserLivery.uasset", StringComparison.OrdinalIgnoreCase)))
                      ?? throw new InvalidOperationException("This car has no slot for a livery of your own.");
            BringImports(key, ct);
            var d = JArray.Parse(JsonConvert.SerializeObject(_p.LoadPackage(key).GetExports()))[0]["Properties"];
            var json = UserJson(_o.UserLivery);
            var defaults = new Dictionary<(string, string), string>(livery);
            var slotDefault = comps.Where(c => c.Mesh != null).GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First());
            ReadMis((d.SelectToken("Override.Components") as JArray ?? []).SelectMany(c => c.SelectToken("Value.Slots") as JArray ?? [])
                .Concat(d["RimMaterials"] as JArray ?? []).Select(s => s["Value"] is JObject v ? Ref(v) : null).Concat(defaults.Values), ct);
            foreach (var comp in d.SelectToken("Override.Components") as JArray ?? [])
                foreach (var s in comp.SelectToken("Value.Slots") as JArray ?? [])
                    if (s["Value"] is JObject v && Ref(v) is { } mi)
                    {
                        var at = ((string)comp["Key"], (string)s["Key"]);
                        livery[at] = mi;
                        if (!_userDone.Add(mi)) continue;
                        // no default livery for the slot: the instance it was made from
                        UserMi(mi, defaults.GetValueOrDefault(at) ?? ParentOf(mi), _o.UserLivery, json, !at.Item1.StartsWith("RimMesh", StringComparison.OrdinalIgnoreCase));
                    }
            var rimJson = json["RimParams"] as JObject ?? [];
            foreach (var r in d["RimMaterials"] as JArray ?? [])
                if (r["Value"] is JObject v && Ref(v) is { } mi && ParentOf(mi) is { } from)
                {
                    userRims[from] = mi;
                    if ((string)r.SelectToken("Key.Row") is { Length: > 0 } row) userRimRows[row] = mi;
                    if (_userDone.Add(mi)) UserMi(mi, from, _o.UserLivery, rimJson, false);
                }
            _log("livery of the player's own: " + Path.GetFileName(_o.UserLivery));
        }

        var worldCache = new Dictionary<string, double[,]>();
        double[,] World(string name)
        {
            if (worldCache.TryGetValue(name, out var m)) return m;
            if (!byName.TryGetValue(name, out var c) || name is "Root" or "DefaultSceneRoot") return Eye();
            var pw = !string.IsNullOrEmpty(c.Parent) ? World(c.Parent) : Eye();
            var s = Eye();
            if (!string.IsNullOrEmpty(c.Socket) && c.Socket != "None")
            {
                var pm = byName.TryGetValue(c.Parent ?? "", out var pc) ? pc.Mesh : null;
                if (SocketsOf(pm).TryGetValue(c.Socket, out var hit)) s = Trs(hit.l, hit.q, [1, 1, 1]);
                else _warn.Add($"socket {c.Socket} not on {pm} ({name})");
            }
            m = Mul(Mul(pw, s), Trs(c.Loc, RotQ(c.Rot[0], c.Rot[1], c.Rot[2]), c.Scale));
            worldCache[name] = m;
            return m;
        }

        // night pods (AuxLights*, pods + their fixture, bumper pod sets too): the option alone decides, whatever the
        // blueprint's own visibility says; several cars leave them visible there and the game hides them by day
        // a part attached under a pod (lens, glass) goes with it
        bool Pod(Comp c)
        {
            for (var (x, n) = (c, 0); x != null && n < 32; n++)
            {
                if (x.Name.Contains("AuxLights", StringComparison.OrdinalIgnoreCase)) return true;
                x = !string.IsNullOrEmpty(x.Parent) && byName.TryGetValue(x.Parent, out var p) ? p : null;
            }
            return false;
        }
        var parts = comps.Where(c => c.Mesh != null && (Pod(c) ? _o.NightPods : c.Visible && !c.HiddenInGame) && c.MainPass && !SkipNames.Any(s => c.Name.Contains(s))
                                     && !c.Mesh.Contains("DummySkeletal")).ToList();
        var session = new ExportSession((_, _) => { });
        var meshSlots = new Dictionary<string, List<(string slot, string mat)>>(StringComparer.OrdinalIgnoreCase);
        var meshUvs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // the UV channels the mesh really has
        foreach (var mesh in parts.Select(c => c.Mesh).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var exports = _p.LoadPackage(FileOf(mesh)).GetExports().ToList();
            var slots = new List<(string, string)>();
            if (exports.OfType<UStaticMesh>().FirstOrDefault() is { } sm)
            {
                foreach (var s in sm.StaticMaterials ?? []) slots.Add((s.MaterialSlotName.Text, s.MaterialInterface?.Load<UMaterialInterface>()?.GetPathName()));
                if (sm.RenderData?.LODs is { Length: > 0 } sl && sl[0].VertexBuffer is { } svb) meshUvs[mesh] = svb.NumTexCoords;
                session.Add(sm);
            }
            else if (exports.OfType<USkeletalMesh>().FirstOrDefault() is { } sk)
            {
                foreach (var s in sk.SkeletalMaterials ?? []) slots.Add((s.MaterialSlotName.Text, s.MaterialInterface?.Load<UMaterialInterface>()?.GetPathName()));
                if (sk.LODModels is { Length: > 0 } kl) meshUvs[mesh] = kl[0].NumTexCoords;
                session.Add(sk);
            }
            else { _warn.Add("not a mesh: " + mesh); continue; }
            meshSlots[mesh] = slots;
        }
        var exportOpts = new ExportOptions(meshFormat: EMeshFormat.Gltf2, naniteMeshFormat: ENaniteMeshFormat.NoNanite, exportMaterials: false);
        await session.RunAsync(_meshDir, exportOpts, null, ct);
        _log($"meshes exported: {meshSlots.Count}");
        foreach (var (mesh, n) in meshUvs)
            if (n >= 1 && RepeatLastUv(Path.Combine(_meshDir, Path.ChangeExtension(FileOf(mesh), ".glb")), n) is var k and > 0)
                _log($"{Path.GetFileNameWithoutExtension(mesh)}: {n} UV channel(s), {k} missing one(s) read the last, as in the game");

        // the material a part's slot shows: the component's own, then the livery's, then the player's rims
        string SlotMi(Comp c, List<(string slot, string mat)> mslots, int i)
        {
            var mi = mslots[i].mat?.Split('.')[0];
            if (i < c.Overrides.Count && c.Overrides[i] != null) mi = c.Overrides[i].Split('.')[0];
            if (livery.TryGetValue((c.Name, mslots[i].slot), out var lv)) mi = lv;
            // the game gives a wheel the player's instance by the rim it has, whatever its slot or the livery names
            if (mi != null && c.Name.StartsWith("RimMesh", StringComparison.OrdinalIgnoreCase)
                && Regex.Match(c.Mesh, @"/Rims/([^/]+)/", RegexOptions.IgnoreCase) is { Success: true } at
                && mi.Contains(at.Value, StringComparison.OrdinalIgnoreCase) && userRimRows.TryGetValue(at.Groups[1].Value, out var own)) return own;
            return mi != null && userRims.TryGetValue(mi, out var rim) ? rim : mi;
        }
        var shown = parts.Where(c => meshSlots.ContainsKey(c.Mesh)).SelectMany(c => Enumerable.Range(0, meshSlots[c.Mesh].Count).Select(i => SlotMi(c, meshSlots[c.Mesh], i)))
            .Where(m => m != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        ReadMis(shown, ct);
        MakePngs(shown.Select(LoadMi).Where(m => m?.Root != null).ToList(), ct);
        _log("textures made");

        var jparts = new JArray();
        var materials = new JObject();
        foreach (var c in parts)
        {
            if (!meshSlots.TryGetValue(c.Mesh, out var mslots)) continue;
            var rel = FileOf(c.Mesh);
            var glb = Path.Combine(_meshDir, Path.ChangeExtension(rel, ".glb")).Replace('\\', '/');
            if (!File.Exists(glb)) { _warn.Add("missing glb " + rel); continue; }
            var slots = new JArray();
            for (int i = 0; i < mslots.Count; i++)
            {
                var (slot, mat) = mslots[i];
                var mi = SlotMi(c, mslots, i);
                slots.Add(new JObject { ["index"] = i, ["slot"] = slot, ["glb_material"] = mat?.Split('.').Last(), ["mi"] = mi });
                if (mi != null && materials[mi] == null)
                {
                    var m = LoadMi(mi);
                    var jm = m != null && m.Root != null ? JobMaterial(m) : null;
                    if (jm != null) materials[mi] = jm;
                }
            }
            var (l, q, s) = Decompose(World(c.Name));
            jparts.Add(new JObject
            {
                ["name"] = c.Name, ["glb"] = glb, ["loc"] = new JArray(l), ["quat"] = new JArray(q), ["scale"] = new JArray(s), ["slots"] = slots,
            });
        }

        // per view: Car Studio's camera fit for this car, else the median of the stock fits; each view's passes
        var renders = new JArray();
        var posts = new JObject();
        JToken mpc34 = null;
        foreach (var view in _o.Views ?? Options.AllViews)
        {
            if (_studio["camera"]?[view] is not JObject cam || _studio["recipe"]?[view] is not JObject recipe)
            {
                _warn.Add("this Car Studio has no " + view + " view");
                continue;
            }
            var fit = (JObject)cam["fits"][_name] ?? (JObject)cam["median"];
            var camera = new JObject { ["loc"] = fit["loc"], ["rot"] = fit["rot"], ["focal_mm"] = fit["focal_mm"], ["sensor_width_mm"] = cam["sensor_width_mm"], ["res"] = cam["res"] };
            // no fit: the studio frames the car itself like the stock cars (cam "frame": where they sit in the picture)
            if (cam["fits"][_name] == null)
            {
                if (cam["frame"] is JObject frame) { camera["auto"] = frame.DeepClone(); _log("no " + view + " camera fit for " + _o.Car + ": framed like the stock cars"); }
                else _warn.Add("no " + view + " camera fit for " + _o.Car + ": median of the stock fits");
            }
            var mpc = new JObject { ["RoughnessMin"] = recipe["rough_min"] };
            mpc34 ??= mpc;
            foreach (var r in recipe["renders"])
                renders.Add(new JObject
                {
                    ["level"] = r["level"], ["variant"] = r["variant"], ["sub"] = view, ["name"] = _o.Car + (string)r["suffix"],
                    ["spp"] = r["spp"], ["camera"] = camera.DeepClone(), ["mpc"] = mpc.DeepClone(),
                });
            if (recipe["post"] is JObject post) posts[view] = post.DeepClone();
        }
        if (renders.Count == 0) throw new InvalidOperationException("Car Studio has none of the views asked for.");
        var job = new JObject
        {
            ["car"] = _o.Car, ["source"] = bcKey, ["out_dir"] = Path.Combine(_o.OutDir, "renders").Replace('\\', '/'),
            ["mpc"] = mpc34, ["posts"] = posts,
            ["parts"] = jparts, ["materials"] = materials, ["renders"] = renders, ["warnings"] = new JArray(_warn),
        };
        // renamed into place: a studio already running takes it as soon as it is there
        var jobPath = Path.Combine(_o.OutDir, "job.json");
        File.WriteAllText(jobPath + ".tmp", job.ToString(Formatting.Indented));
        File.Move(jobPath + ".tmp", jobPath, overwrite: true);
        _log($"job {jobPath}: {jparts.Count} parts, {materials.Count} materials, {_pngs.Values.Count(v => v != null)} textures, {_warn.Count} warnings");
        return jobPath;
    }
}
