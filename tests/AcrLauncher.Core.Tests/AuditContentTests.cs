using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>The mod check, the merge and what they share, when something goes wrong half-way.</summary>
public sealed class AuditContentTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("acrl-audit-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string File_(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    [Fact]
    public void New_fixes_replace_the_old_ones()
    {
        var old = File_("mods/A.utoc", "old");
        var on = File_("mods/B.utoc", "gone");
        var off = File_("off/B.utoc", "gone too"); // the same name, switched off
        var temp = File_("mods/A.utoc.new", "new");
        ModConvert.Swap([old, on, off, Path.Combine(_root, "mods", "missing.pak")], [(temp, old)], Path.Combine(_root, "aside"));
        Assert.Equal("new", File.ReadAllText(old));
        Assert.Equal(["A.utoc"], Directory.GetFiles(Path.Combine(_root, "mods")).Select(Path.GetFileName));
        Assert.False(File.Exists(off));
    }

    [Fact]
    public void A_fix_that_cant_be_put_in_leaves_the_old_ones()
    {
        var a = File_("mods/A.utoc", "old A");
        var b = File_("mods/B.utoc", "old B");
        var temp = File_("mods/A.utoc.new", "new A");
        var missing = Path.Combine(_root, "mods", "C.utoc.new");
        Assert.ThrowsAny<IOException>(() => ModConvert.Swap([a, b], [(temp, a), (missing, Path.Combine(_root, "mods", "C.utoc"))], Path.Combine(_root, "aside")));
        Assert.Equal("old A", File.ReadAllText(a));
        Assert.Equal("old B", File.ReadAllText(b));
    }

    [Fact]
    public void A_switched_off_copy_that_stays_doesnt_undo_the_install()
    {
        File_("work/built/New.utoc", "new");
        var off = File_("off/Old.utoc", "old");
        var report = new TableMerge.Report();
        using (new FileStream(off, FileMode.Open, FileAccess.Read, FileShare.None))
            TableMerge.InstallContainer(Path.Combine(_root, "work", "built"), Path.Combine(_root, "mods", "Merged"), Path.Combine(_root, "off"), report);
        Assert.True(File.Exists(Path.Combine(_root, "mods", "Merged", "New.utoc")));
        Assert.Single(report.Problems);
    }

    [Fact]
    public void Only_one_writes_to_the_mods_folder_at_a_time()
    {
        var ran = false;
        TableMerge.Report? second = null;
        TableMerge.Alone(new(), () =>
        {
            // another thread, as another program: refused at once, not waited for
            var t = new Thread(() => second = TableMerge.Alone(new(), () => { ran = true; return new(); }));
            t.Start();
            Assert.True(t.Join(10000));
            return new();
        });
        Assert.False(ran);
        Assert.False(second!.Ok);
        Assert.NotEqual("", second.Summary);
    }

    [Theory]
    [InlineData("Error: failed to write to file `x`\n\nCaused by:\n    There is not enough space on the disk. (os error 112)\n", true)]
    [InlineData("called `Result::unwrap()` on an `Err` value: Os { code: 32, kind: Uncategorized, message: \"in use\" }", true)]
    [InlineData("Error: Oodle loader error: Oodle libloading error LoadLibraryExW", true)]
    [InlineData("Error: Oodle decompression failed: expected 10 output bytes, got 0", false)]
    [InlineData("thread 'main' panicked at src\\asset.rs:112: failed to parse package (os error 1120)", false)]
    public void Retoc_errors_about_the_pc_are_told_from_those_about_a_package(string output, bool pc) =>
        Assert.Equal(pc, TableMerge.PcTrouble(output) != null);

    /// <summary>cmd.exe in retoc's place, with a stand-in for the Oodle runtime beside it.</summary>
    string FakeRetoc()
    {
        var exe = Path.Combine(_root, "retoc.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), exe);
        File_("oo2core_9_win64.dll", "");
        return exe;
    }

    [Fact]
    public void A_full_disk_isnt_taken_for_a_bad_package()
    {
        var exe = FakeRetoc();
        Assert.Throws<TableMerge.RetocUnavailableException>(() => TableMerge.Run(exe, "/c", "echo no space (os error 112)& exit 3"));
        Assert.Equal(typeof(InvalidOperationException), Record.Exception(() => TableMerge.Run(exe, "/c", "echo bad package& exit 3"))?.GetType());
    }

    [Fact]
    public void A_cancel_stops_retoc()
    {
        var exe = FakeRetoc();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => TableMerge.Run(exe, cts.Token, "/c", "ping -n 60 127.0.0.1"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
    }
}
