using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>
/// The launcher's work folders link the game's containers. On a drive that can't hard-link (exFAT, FAT32) they were
/// silently copied, tens of GB a mod, until a player's 1 TB drive was full (2026-12-19). Copies now keep room free,
/// stop when asked, and leave no half file.
/// </summary>
public class WorkCopyTests
{
    static (string Dir, string From) Source(int bytes)
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-copy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var from = Path.Combine(dir, "pakchunk0-Windows.ucas");
        var data = new byte[bytes];
        new Random(7).NextBytes(data);
        File.WriteAllBytes(from, data);
        return (dir, from);
    }

    [Fact]
    public void Without_hard_links_the_file_is_copied_whole()
    {
        var (dir, from) = Source(9 << 20); // over two copy chunks
        try
        {
            TableMerge.TestNoHardLinks.Value = true;
            TableMerge.TestReserve.Value = 0;
            var to = Path.Combine(dir, "stage", "pakchunk0-Windows.ucas");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            TableMerge.Link(from, to);
            Assert.True(TableMerge.SameFile(from, to));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_games_files_are_copied_once_for_all_the_work_folders_of_a_run()
    {
        var (dir, from) = Source(9 << 20);
        var mod = Path.Combine(dir, "mods", "Car_P.ucas");
        Directory.CreateDirectory(Path.GetDirectoryName(mod)!);
        File.WriteAllBytes(mod, [1, 2, 3]);
        try
        {
            TableMerge.TestNoHardLinks.Value = true;
            TableMerge.TestReserve.Value = 0;
            var work = Path.Combine(dir, "work");
            var said = new List<string>();
            string Stage(string name)
            {
                var stage = Directory.CreateDirectory(Path.Combine(work, name, "stage")).FullName;
                foreach (var f in new[] { from, mod }) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
                return Path.Combine(stage, Path.GetFileName(from));
            }
            using (new WorkCopies(dir, work, said.Add))
            {
                var first = Stage("m0");
                Assert.NotEmpty(said);
                File.SetLastWriteTimeUtc(first, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc)); // to know it again
                var beside = Stage("m1"); // while the first is in use: a copy of its own
                Assert.NotEqual(2001, File.GetLastWriteTimeUtc(beside).Year);
                TableMerge.DeleteDir(Path.Combine(work, "m0"));
                Assert.False(Directory.Exists(Path.Combine(work, "m0")));
                var next = Stage("m2");
                Assert.Equal(2001, File.GetLastWriteTimeUtc(next).Year);
                Assert.True(TableMerge.SameFile(from, next));
                TableMerge.DeleteDir(work);
                Assert.False(Directory.Exists(work));
                Assert.True(TableMerge.SameFile(from, Stage("m3"))); // nothing left to take: copied again
            }
            Assert.Null(WorkCopies.Now);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(mod));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_report_names_the_games_drive() =>
        Assert.Matches(@"^\S.*, \w+, \d+ GB free of \d+ GB$", ProblemReport.DriveKind(Path.GetTempPath()));

    [Fact]
    public void A_copy_that_would_fill_the_drive_is_refused_and_leaves_nothing()
    {
        var (dir, from) = Source(1 << 20);
        try
        {
            TableMerge.TestNoHardLinks.Value = true;
            TableMerge.TestReserve.Value = long.MaxValue / 2; // more than any drive has free
            var to = Path.Combine(dir, "copy.ucas");
            Assert.Throws<TableMerge.DiskFullException>(() => TableMerge.Link(from, to));
            Assert.False(File.Exists(to));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_stopped_copy_leaves_no_half_file()
    {
        var (dir, from) = Source(9 << 20);
        try
        {
            TableMerge.TestNoHardLinks.Value = true;
            TableMerge.TestReserve.Value = 0;
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var to = Path.Combine(dir, "copy.ucas");
            Assert.ThrowsAny<OperationCanceledException>(() => TableMerge.Link(from, to, cts.Token));
            Assert.False(File.Exists(to));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Work_folders_go_even_with_links_to_read_only_files()
    {
        var (dir, from) = Source(1000);
        var stage = Path.Combine(dir, "stage", "sub");
        Directory.CreateDirectory(stage);
        File.SetAttributes(from, FileAttributes.ReadOnly);
        try
        {
            var to = Path.Combine(stage, "pakchunk0-Windows.ucas");
            TableMerge.Link(from, to);
            TableMerge.Link(from, to); // in place of the one there
            TableMerge.DeleteDir(Path.Combine(dir, "stage"));
            Assert.False(Directory.Exists(stage));
            Assert.Equal(1000, new FileInfo(from).Length); // the mod's own file: whole, and read-only as it was
            Assert.True(new FileInfo(from).IsReadOnly);
        }
        finally { File.SetAttributes(from, FileAttributes.Normal); Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_room_kept_free_is_20_GB_or_5_percent()
    {
        Assert.Equal(20L << 30, TableMerge.ReserveBytes(256L << 30));
        Assert.Equal((1L << 40) / 20, TableMerge.ReserveBytes(1L << 40));
    }
}
