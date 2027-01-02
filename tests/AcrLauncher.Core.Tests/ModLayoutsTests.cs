using System.Collections.Concurrent;
using AcrLauncher.Content;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Core.Tests;

/// <summary>The record that lets a mod check after a game update read only the packages whose layout changed.</summary>
public class ModLayoutsTests
{
    static UsmapSchema Schema(string name, string? super, bool fromAsset, params (string Name, UsmapPropertyData Data)[] props)
    {
        var d = new ConcurrentDictionary<int, UsmapProperty>();
        for (var i = 0; i < props.Length; i++) d[i] = new UsmapProperty(props[i].Name, (ushort)i, 0, 1, props[i].Data);
        return new UsmapSchema(name, super, (ushort)props.Length, d, false, null, fromAsset);
    }

    /// <summary>A build's mappings: a native actor, a native struct it holds (with <paramref name="vecProps"/> floats),
    /// a native mesh class; plus a blueprint actor (read from a package) made of the native actor and struct.</summary>
    static Usmap Build(int vecProps)
    {
        var u = new Usmap();
        u.Schemas ??= new Dictionary<string, UsmapSchema>(StringComparer.OrdinalIgnoreCase);
        u.Schemas["Vec"] = Schema("Vec", null, false, Enumerable.Range(0, vecProps).Select(i => ("X" + i, new UsmapPropertyData(EPropertyType.FloatProperty))).ToArray());
        u.Schemas["Actor"] = Schema("Actor", null, false, ("Hidden", new UsmapPropertyData(EPropertyType.BoolProperty)));
        u.Schemas["Mesh"] = Schema("Mesh", null, false, ("Lod", new UsmapPropertyData(EPropertyType.IntProperty)));
        u.Schemas["BP_Prop_C"] = Schema("BP_Prop_C", "Actor", true, ("Where", new UsmapStructData("Vec")));
        return u;
    }

    static (int Set, bool Blueprints) Add(ModLayouts.Builder b, Usmap u, params string[] classes)
    {
        var (n, e) = (new HashSet<string>(), new HashSet<string>());
        Assert.True(ModLayouts.AddNatives(u, classes, n, e, out var bp));
        return (b.Add(n, e, bp), bp);
    }

    [Fact]
    public void A_blueprint_is_followed_to_the_natives_it_is_made_of()
    {
        var u = Build(3);
        var (n, e) = (new HashSet<string>(), new HashSet<string>());
        Assert.True(ModLayouts.AddNatives(u, ["BP_Prop_C"], n, e, out var bp));
        Assert.True(bp);
        Assert.Equal(["Actor", "Vec"], n.Order());
        Assert.False(ModLayouts.AddNatives(u, ["Unknown"], n, e, out _)); // a layout that can't be told: read every time
    }

    [Fact]
    public void Only_packages_whose_layout_changed_are_read_again()
    {
        var old = Build(3);
        var b = new ModLayouts.Builder(old);
        var map = Add(b, old, "BP_Prop_C");      // a map of blueprint props: Actor + Vec
        var mesh = Add(b, old, "Mesh");          // a mesh
        var mesh2 = Add(b, old, "Mesh");         // another: same set
        Assert.Equal(mesh.Set, mesh2.Set);
        var rec = new ModLayouts { Sets = b.Sets, Packages = [map.Set, mesh.Set, ModLayouts.Reread, ModLayouts.TooLarge] };

        // nothing changed: all but the material instance (Reread) and the too large one carry over
        Assert.Equal([true, true, false, false], rec.Same(Build(3), parentsSame: true));
        // the update adds a float to Vec: the map (through its blueprint) is read again, the mesh isn't
        Assert.Equal([false, true, false, false], rec.Same(Build(4), parentsSame: true));
        // a game blueprint changed: what's made of blueprints is read again
        Assert.Equal([false, true, false, false], rec.Same(Build(3), parentsSame: false));
    }

    [Fact]
    public void A_record_is_kept_per_mod_and_an_older_kind_is_ignored()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-layouts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var u = Build(3);
            var b = new ModLayouts.Builder(u);
            var rec = new ModLayouts { Build = "1", Fingerprint = "f", Packages = [Add(b, u, "Mesh").Set], Parents = { ["acr/Content/BP.uasset"] = "AB" } };
            rec.Sets = b.Sets;
            rec.Save(dir, "Stages/Mod_P");
            var back = ModLayouts.Load(dir, "stages/mod_p"); // mod ids compare without case
            Assert.NotNull(back);
            Assert.Equal("f", back.Fingerprint);
            Assert.Equal("AB", back.Parents["acr/Content/BP.uasset"]);
            Assert.Equal([true], back.Same(u, true));
            Assert.Null(ModLayouts.Load(dir, "Other_P"));

            rec.Version = ModLayouts.RecordVersion - 1;
            rec.Save(dir, "Stages/Mod_P");
            Assert.Null(ModLayouts.Load(dir, "Stages/Mod_P"));
            ModLayouts.Forget(dir, "Stages/Mod_P");
            Assert.Empty(Directory.EnumerateFiles(dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
