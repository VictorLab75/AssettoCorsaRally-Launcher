using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AcrLauncher.Setup;

/// <summary>
/// Installs ACR Launcher for the current user (no admin rights):
/// <list type="bullet">
/// <item>files: %LOCALAPPDATA%\Programs\ACR Launcher (an update replaces the files the last install put there; files
/// the launcher or the user added are left alone);</item>
/// <item>Start menu shortcut, desktop shortcut if wanted;</item>
/// <item>an entry in Windows' installed apps, whose Uninstall runs uninstall.cmd in the install folder.</item>
/// </list>
/// The launcher's settings (%APPDATA%\AcrLauncher, %LOCALAPPDATA%\AcrLauncher) are never touched. In the game, the
/// Switches (tests, scripts): /dir &lt;folder&gt; /quiet /noshortcuts /noregistry /nolaunch /noue4ss /game &lt;folder&gt;
/// /update (from the launcher's own update: asks nothing, opens the launcher at the end)
/// /sac &lt;0|1|2&gt; (as if Smart App Control were off / on / evaluating) /lang &lt;Windows language id&gt; (its message's).
/// </summary>
static class Program
{
    const string AppName = "ACR Launcher";
    const string ExeName = "AcrLauncher.exe";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AcrLauncher";
    const string Manifest = "installed-files.txt";
    /// <summary>Marks a folder the installer created (or found empty): the uninstaller removes it whole.</summary>
    const string OwnedMark = "installed-folder.txt";
    /// <summary>Files the app itself writes next to itself (BundledTools, TableMerge.PrepareRetoc).</summary>
    static readonly string[] LauncherWritten =
    [
        @"tools\acr-mappings.exe", @"tools\acr-mappings.bundled.json", @"tools\acr-mappings.LICENSE-MIT.txt",
        @"tools\acr-mappings.LICENSE-APACHE.txt", @"tools\acr-mappings.THIRD_PARTY_NOTICES.md", @"tools\retoc\oo2core_9_win64.dll",
    ];

    static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "?" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        string? Arg(string name) { var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        bool Has(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        var quiet = Has("/quiet");
        var update = Has("/update");
        var ask = !quiet && !update;
        var defaultDir = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName));
        var dir = Path.GetFullPath(Arg("/dir") ?? defaultDir);
        var title = $"{AppName} {Version} setup";
        var exe = Path.Combine(dir, ExeName);

        try
        {
            using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.tar.br")
                                ?? throw new InvalidOperationException($"This setup carries no {AppName} (built without its payload).");
            if (ask && Ask(title, $"Install {AppName} {Version}?\n\nFolder: {dir}\n\n" +
                    (Open(exe).Count > 0 ? $"{AppName} is open: it will be closed first.\n\n" : "") +
                    "Your settings are not changed. If the game has no UE4SS (quick launch needs it), it is installed into the game too; a UE4SS already there is left as it is.", MB_ICONQUESTION) != IDYES)
                return 1;

            // Smart App Control blocks what isn't signed: said before installing, as Windows itself says little or nothing
            var sac = SmartAppControl.IsOn(int.TryParse(Arg("/sac"), out var s) ? s : SacState());
            var lang = int.TryParse(Arg("/lang"), out var l0) ? l0 : GetUserDefaultUILanguage();
            if (sac && quiet) Console.Error.WriteLine(SmartAppControl.Before(AppName, 0));
            else if (sac && ask && Ask(title, SmartAppControl.Before(AppName, lang), MB_ICONWARNING) != IDYES) return 1;

            // the app holds its files open while it runs
            while (!CloseApp(exe))
            {
                if (quiet) throw new InvalidOperationException($"{AppName} is running.");
                if (Show(title, $"{AppName} is still open. If it asks something, answer it there. Otherwise close it, then press Retry.", MB_RETRYCANCEL | MB_ICONWARNING) != IDRETRY) return 1;
            }

            // the whole folder is ours (the uninstaller may remove it) only when it is the launcher's own default folder,
            // was new or empty, or was ours before
            var owned = string.Equals(dir.TrimEnd('\\'), defaultDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                        !Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir).Any() || File.Exists(Path.Combine(dir, OwnedMark));
            var bytes = Install(payload, dir);
            if (owned) File.WriteAllText(Path.Combine(dir, OwnedMark), AppName + " owns this folder: its uninstaller removes it whole.\r\n");
            if (!File.Exists(exe)) throw new FileNotFoundException($"{ExeName} is missing from the package.");

            var desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
            var startLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
            var links = new List<string>();
            if (!Has("/noshortcuts"))
            {
                links.Add(startLink);
                if (File.Exists(desktopLink) || (ask && Ask(title, "Add a shortcut on the desktop?", MB_ICONQUESTION) == IDYES))
                    links.Add(desktopLink);
            }
            // uninstaller and installed-apps entry first: a shortcut that fails must not leave an install with no way out
            var uninstaller = WriteUninstaller(dir, links, registry: !Has("/noregistry"), owned);
            if (!Has("/noregistry")) Register(dir, exe, uninstaller, bytes);
            var linkErrors = new List<string>();
            foreach (var l in links)
                try { Shortcut(l, exe, dir); }
                catch (Exception e) { linkErrors.Add(e.Message); }
            if (linkErrors.Count > 0)
            {
                if (quiet) Console.Error.WriteLine(string.Join(Environment.NewLine, linkErrors));
                else Show(title, $"{AppName} is installed, but a shortcut could not be made:\n\n" + string.Join("\n", linkErrors) +
                          $"\n\nStart it from {exe}.", MB_OK | MB_ICONWARNING);
            }

            var ue4ss = "";
            var ran = true; // false: the installed launcher couldn't run at all
            // quick launch and the launcher's other in-game features need UE4SS: put into the game when it has none
            if (!Has("/noue4ss"))
            {
                ue4ss = EnsureUe4ss(exe, dir, Arg("/game"), out ran);
                if (quiet && ue4ss != "") Console.WriteLine(ue4ss);
            }
            if (sac && !ran)
            {
                if (quiet) Console.Error.WriteLine(SmartAppControl.Blocked(AppName, 0));
                else Show(title, SmartAppControl.Blocked(AppName, lang), MB_OK | MB_ICONWARNING);
                return 0;
            }
            if (!Has("/nolaunch") && (update || ask &&
                Ask(title, $"{AppName} {Version} is installed.{(ue4ss != "" ? "\n\n" + ue4ss : "")}\n\nStart it now?", MB_ICONINFORMATION) == IDYES))
                Start(exe, dir);
            return 0;
        }
        catch (Exception ex)
        {
            if (!quiet) Show(title, "The installation failed:\n\n" + ex.Message, MB_OK | MB_ICONERROR);
            else Console.Error.WriteLine(ex.Message);
            // the launcher closed for this: back to it (the version before, when nothing was replaced yet)
            if (update && !Has("/nolaunch") && File.Exists(exe)) try { Start(exe, dir); } catch { }
            return 2;
        }
    }

    static void Start(string exe, string dir) => Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true });

    /// <summary>The app's copies running from this folder. One
    /// that Windows doesn't let us look into, as when it runs as administrator, counts.</summary>
    static List<Process> Open(string exe) =>
        Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)).Where(p =>
        {
            try { return p.MainModule?.FileName is not { } at || at.Equals(exe, StringComparison.OrdinalIgnoreCase); }
            catch (InvalidOperationException) { return false; } // it has just closed
            catch (System.ComponentModel.Win32Exception) { try { return !p.HasExited; } catch { return true; } }
        }).ToList();

    /// <summary>Still held by a running copy, whatever the path it was started by.</summary>
    static bool InUse(string exe)
    {
        if (!File.Exists(exe)) return false;
        try { using var f = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); return false; }
        catch (UnauthorizedAccessException) { return false; } // not ours to write: the installation says so
        catch (IOException) { return true; }
    }

    /// <summary>Closes the open app as its own X does (it asks about edits not saved, or mods being moved) and waits for it
    /// to be gone. False when it is still open after 15 seconds; never forced.</summary>
    static bool CloseApp(string exe)
    {
        var asked = new HashSet<int>();
        for (var until = Environment.TickCount64 + 15_000; ; Thread.Sleep(250))
        {
            var open = Open(exe);
            if (open.Count == 0 && !InUse(exe)) return true;
            if (Environment.TickCount64 > until) return false;
            foreach (var p in open)
                try { if (!asked.Contains(p.Id) && p.CloseMainWindow()) asked.Add(p.Id); } // once: each time it would ask again
                catch (InvalidOperationException) { }
        }
    }

    /// <summary>Unpacks the app beside the installed one, then puts all of it in place at once (<see cref="FileSwap"/>: a full
    /// disk or a file held by another program leaves the version before whole); removes what the previous install put there
    /// and this one no longer has.</summary>
    static long Install(Stream payload, string dir)
    {
        Directory.CreateDirectory(dir);
        var manifest = Path.Combine(dir, Manifest);
        var old = File.Exists(manifest) ? File.ReadAllLines(manifest).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var now = new List<string>();
        long bytes = 0;
        var stage = FileSwap.NewStage(dir);
        try
        {
            // one solid tar, Brotli-compressed (tools/pack)
            using (var brotli = new BrotliStream(payload, CompressionMode.Decompress))
            using (var tar = new TarReader(brotli))
                while (tar.GetNextEntry() is { } e)
                {
                    if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || e.DataStream == null) continue;
                    var rel = e.Name.Replace('/', '\\');
                    var to = Path.GetFullPath(Path.Combine(stage, rel));
                    if (!to.StartsWith(stage + "\\", StringComparison.OrdinalIgnoreCase)) continue; // never outside the folder
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    using (var f = File.Create(to)) e.DataStream.CopyTo(f);
                    now.Add(rel);
                    bytes += e.Length;
                }
            FileSwap.Apply(stage, dir, now);
        }
        finally { FileSwap.Delete(stage); }
        foreach (var rel in old.Except(now, StringComparer.OrdinalIgnoreCase))
        {
            var f = Path.Combine(dir, rel);
            try { if (File.Exists(f)) File.Delete(f); } catch { /* in use or gone: left */ }
        }
        File.WriteAllLines(manifest, now);
        return bytes;
    }

    /// <summary>Runs the installed launcher's own UE4SS check (<c>--ensure-ue4ss</c>: no window, same code as in the
    /// launcher). Returns the line to show; never throws (the launcher installs it later, when a feature needs it).
    /// <paramref name="ran"/>: false when the launcher itself never got to run (it always leaves its answer in the file).</summary>
    static string EnsureUe4ss(string exe, string dir, string? game, out bool ran)
    {
        ran = true;
        var result = Path.Combine(Path.GetTempPath(), $"acrlauncher-ue4ss-{Guid.NewGuid():N}.txt");
        try
        {
            var psi = new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--ensure-ue4ss");
            psi.ArgumentList.Add(result);
            if (!string.IsNullOrEmpty(game)) { psi.ArgumentList.Add("--game"); psi.ArgumentList.Add(game); }
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(120_000)) { try { p.Kill(); } catch { } return "UE4SS: the check took too long. The launcher installs it when quick launch needs it."; }
            var msg = File.Exists(result) ? File.ReadAllText(result).Trim() : "";
            ran = File.Exists(result) || p.ExitCode is 0 or 1 or 3;
            return p.ExitCode switch
            {
                0 => msg,
                1 => "",   // already there: nothing to say
                3 => "The game wasn't found, so UE4SS wasn't installed yet: the launcher installs it when quick launch needs it.",
                _ => "UE4SS couldn't be installed in the game: " + msg,
            };
        }
        catch (Exception e) { ran = false; return "UE4SS couldn't be checked: " + e.Message; }
        finally { try { File.Delete(result); } catch { } }
    }

    /// <summary>A .lnk through the shell's own scripting object (PowerShell; no COM interop in a trimmed exe).</summary>
    static void Shortcut(string link, string exe, string dir)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var script = $"$s = (New-Object -ComObject WScript.Shell).CreateShortcut({Q(link)}); " +
                     $"$s.TargetPath = {Q(exe)}; $s.WorkingDirectory = {Q(dir)}; $s.IconLocation = {Q(exe + ",0")}; " +
                     $"$s.Description = {Q(AppName)}; $s.Save()";
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                     Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || !File.Exists(link)) throw new InvalidOperationException("Could not create the shortcut " + link + ": " + err.Trim());
    }

    /// <summary>uninstall.cmd: asks, removes the shortcuts, the installed-apps entry and the install folder.</summary>
    static string WriteUninstaller(string dir, List<string> links, bool registry, bool owned)
    {
        static string Esc(string s) => s.Replace("%", "%%");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine($"title Uninstall {AppName}");
        sb.AppendLine($"tasklist /fi \"imagename eq {ExeName}\" | find /i \"{ExeName}\" >nul && (echo Close {AppName} first, then uninstall again. & pause & exit /b 1)");
        sb.AppendLine($"echo This removes {AppName} from \"{Esc(dir)}\".");
        sb.AppendLine("echo Your settings, the game and its mods are kept.");
        // nothing here deletes these: say where they are, for who wants them gone
        sb.AppendLine("echo Also kept: the picture cache and speech models in \"%LOCALAPPDATA%\\AcrLauncher\",");
        sb.AppendLine("echo and the launcher's own mods in the game (merged tables, mod fixes, pacenotes, UE4SS mods).");
        // the optional Car Studio download of the launcher
        var carStudio = "%LOCALAPPDATA%\\AcrLauncher\\CarStudio";
        sb.AppendLine($"if exist \"{carStudio}\" echo Car Studio, which this launcher downloaded, is removed too.");
        sb.AppendLine("choice /c YN /m \"Uninstall\"");
        sb.AppendLine("if errorlevel 2 exit /b 1");
        foreach (var l in links) sb.AppendLine($"del \"{Esc(l)}\" >nul 2>&1");
        if (registry) sb.AppendLine($"reg delete \"HKCU\\{UninstallKey}\" /f >nul 2>&1");
        sb.AppendLine("cd /d \"%TEMP%\"");
            foreach (var d in new[] { "", ".new" }) sb.AppendLine($"if exist \"{carStudio}{d}\" rmdir /s /q \"{carStudio}{d}\"");
            sb.AppendLine($"del /f /q \"{carStudio}.download\" \"{carStudio}.download.part\" >nul 2>&1");
        if (owned)
        {
            // the folder holds this script: removed once the script has stopped running
            sb.AppendLine($"(goto) 2>nul & rmdir /s /q \"{Esc(dir)}\"");
        }
        else
        {
            // installed into a folder that had other things in it: only the app's own files go
            var files = File.ReadAllLines(Path.Combine(dir, Manifest)).Where(l => l.Length > 0).ToList();
            files.AddRange(LauncherWritten);
            foreach (var f in files) sb.AppendLine($"del /f /q \"{Esc(Path.Combine(dir, f))}\" >nul 2>&1");
            sb.AppendLine($"del /f /q \"{Esc(Path.Combine(dir, Manifest))}\" >nul 2>&1");
            // emptied folders, deepest first (rmdir without /s leaves a folder that still has something in it)
            var dirs = files.Select(f => Path.GetDirectoryName(f)).Where(d => !string.IsNullOrEmpty(d))
                .SelectMany(d => Enumerable.Range(1, d!.Split('\\').Length).Select(n => string.Join('\\', d.Split('\\').Take(n))))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Length);
            foreach (var d in dirs) sb.AppendLine($"rmdir \"{Esc(Path.Combine(dir, d))}\" >nul 2>&1");
            sb.AppendLine($"(goto) 2>nul & del /f /q \"{Esc(Path.Combine(dir, "uninstall.cmd"))}\" & rmdir \"{Esc(dir)}\" >nul 2>&1");
        }
        var path = Path.Combine(dir, "uninstall.cmd");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false)); // read as UTF-8: chcp 65001 above
        return path;
    }

    static void Register(string dir, string exe, string uninstaller, long bytes)
    {
        using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
        k.SetValue("DisplayName", AppName);
        k.SetValue("DisplayVersion", Version);
        k.SetValue("DisplayIcon", exe + ",0");
        k.SetValue("InstallLocation", dir);
        k.SetValue("UninstallString", $"cmd.exe /c \"\"{uninstaller}\"\"");
        k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, bytes / 1024), RegistryValueKind.DWord);
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    /// <summary>Smart App Control's state as Windows keeps it; null where there is none (Windows 10) or it can't be read.</summary>
    static object? SacState()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(SmartAppControl.Key); return k?.GetValue(SmartAppControl.Value); }
        catch { return null; }
    }

    // CultureInfo can't tell: the setup is built with InvariantGlobalization
    [DllImport("kernel32.dll")]
    static extern ushort GetUserDefaultUILanguage();

    // --- message boxes ---
    const uint MB_OK = 0, MB_YESNO = 4, MB_RETRYCANCEL = 5, MB_ICONERROR = 0x10, MB_ICONQUESTION = 0x20, MB_ICONWARNING = 0x30,
        MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000;
    const int IDYES = 6, IDRETRY = 4;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    static int Show(string title, string text, uint type) => MessageBoxW(IntPtr.Zero, text, title, type | MB_SETFOREGROUND);
    static int Ask(string title, string text, uint icon) => Show(title, text, MB_YESNO | icon);
}
