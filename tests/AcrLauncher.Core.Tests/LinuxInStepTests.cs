using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>The launcher is released for Windows and Linux together (docs/LINUX.md, "Keep it in step"): new code that only
/// works on Windows fails here until it says what happens on Linux.</summary>
public class LinuxInStepTests
{
    static string Src([CallerFilePath] string me = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "src"));

    /// <summary>Every source file the Linux package is built from: not the installer.</summary>
    static IEnumerable<(string Name, string Text)> Files() =>
        Directory.EnumerateFiles(Src(), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetRelativePath(Src(), f).Replace('\\', '/'), File: f))
            .Where(f => !Regex.IsMatch(f.Name, @"/(bin|obj)/|^AcrLauncher\.Setup/|^AcrLauncher\.CarStudio/"))
            .Select(f => (f.Name, File.ReadAllText(f.File)));

    [Fact]
    public void Windows_only_calls_say_what_happens_on_Linux()
    {
        var windows = new Regex(@"(Dll|Library)Import\(""(?!libc"")|Microsoft\.Win32\.Registry|""(explorer|cmd|powershell|wevtutil)\.exe""");
        var bad = Files().Where(f => windows.IsMatch(f.Text) && !f.Text.Contains("OperatingSystem.IsWindows()")).Select(f => f.Name).ToList();
        Assert.True(bad.Count == 0, "Windows only, with no OperatingSystem.IsWindows() for Linux: " + string.Join(", ", bad));
    }

    [Fact]
    public void The_games_folders_go_through_GameFolders()
    {
        // on Linux they are in the Proton prefix, not in the player's own folders
        var direct = new Regex(@"SpecialFolder\.(LocalApplicationData|MyDocuments)\)\s*,\s*""(acr|My Games)""");
        Assert.Equal([], Files().Where(f => direct.IsMatch(f.Text)).Select(f => f.Name));
    }

    [Fact]
    public void Names_and_locks_go_through_the_shared_helpers()
    {
        Assert.Equal([], Files().Where(f => f.Text.Contains("GetInvalidFileNameChars") && !f.Name.EndsWith("/FileNames.cs")).Select(f => f.Name));
        Assert.Equal([], Files().Where(f => f.Text.Contains(@"""Local\") && !f.Name.EndsWith("/Locks.cs")).Select(f => f.Name));
    }

    [Theory]
    [InlineData("Error: No space left on device (os error 28)", false, true)]
    [InlineData("Error: Permission denied (os error 13)", false, true)]
    [InlineData("Error: No such file or directory (os error 2)", false, false)]
    [InlineData("Error: There is not enough space on the disk. (os error 112)", true, true)]
    [InlineData("Error: os error 28", true, false)]
    public void Retocs_errors_about_the_PC_are_told_from_those_about_a_mod(string output, bool windows, bool pc) =>
        Assert.Equal(pc, TableMerge.PcTrouble(output, windows) != null);

    [Fact]
    public void A_report_names_the_distribution_and_Proton()
    {
        Assert.Equal("Bazzite 41", ProblemReport.DistroName("NAME=\"Bazzite\"\nPRETTY_NAME=\"Bazzite 41\"\nID=bazzite\n"));
        Assert.Null(ProblemReport.DistroName("ID=x\n"));
        var dir = Directory.CreateTempSubdirectory("acrl-proton-version").FullName;
        try
        {
            Assert.Null(ProblemReport.ProtonVersion(Path.Combine(dir, "pfx")));
            File.WriteAllText(Path.Combine(dir, "version"), "9.0-200\n");
            Assert.Equal("9.0-200", ProblemReport.ProtonVersion(Path.Combine(dir, "pfx")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
