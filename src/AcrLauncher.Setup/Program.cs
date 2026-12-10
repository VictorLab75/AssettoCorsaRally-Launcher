using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AcrLauncher.Setup;

/// <summary>
/// Installs ACR Launcher (or, built with TABLE_MERGER, ACR Table Merger) for the current user (no admin rights):
/// <list type="bullet">
/// <item>files: %LOCALAPPDATA%\Programs\ACR Launcher (an update replaces the files the last install put there; files
/// the launcher or the user added are left alone);</item>
/// <item>Start menu shortcut, desktop shortcut if wanted;</item>
/// <item>an entry in Windows' installed apps, whose Uninstall runs uninstall.cmd in the install folder.</item>
/// </list>
/// The launcher's settings (%APPDATA%\AcrLauncher, %LOCALAPPDATA%\AcrLauncher, shared by both apps) and the game are never touched.
/// Switches (tests, scripts): /dir &lt;folder&gt; /quiet /noshortcuts /noregistry /nolaunch.
/// </summary>
static class Program
{
#if TABLE_MERGER
    const string AppName = "ACR Table Merger";
    const string ExeName = "AcrTableMerger.exe";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AcrTableMerger";
#elif PROTOTYPE
    // ACR Launcher Prototype: its own folder, shortcuts and Windows entry, next to the standard launcher
    const string AppName = "ACR Launcher Prototype";
    const string ExeName = "AcrLauncher.exe";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AcrLauncherPrototype";
#else
    const string AppName = "ACR Launcher";
    const string ExeName = "AcrLauncher.exe";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AcrLauncher";
#endif
    const string Manifest = "installed-files.txt";
    /// <summary>Marks a folder the installer created (or found empty): the uninstaller removes it whole.</summary>
    const string OwnedMark = "installed-folder.txt";
    /// <summary>Files the app itself writes next to itself (BundledTools, TableMerge.PrepareRetoc): the same for both apps.</summary>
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
        var defaultDir = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName));
        var dir = Path.GetFullPath(Arg("/dir") ?? defaultDir);
        var title = $"{AppName} {Version} setup";

        try
        {
            using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.tar.br")
                                ?? throw new InvalidOperationException($"This setup carries no {AppName} (built without its payload).");
            if (!quiet && Ask(title, $"Install {AppName} {Version}?\n\nFolder: {dir}\n\n" +
                    "Your settings and the game's files are not changed by the installation.", MB_ICONQUESTION) != IDYES)
                return 1;

            // the app holds its files open while it runs
            while (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)).Length > 0)
            {
                if (quiet) throw new InvalidOperationException($"{AppName} is running.");
                if (Show(title, $"{AppName} is running. Close it, then press Retry.", MB_RETRYCANCEL | MB_ICONWARNING) != IDRETRY) return 1;
            }

            var exe = Path.Combine(dir, ExeName);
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
                if (File.Exists(desktopLink) || (!quiet && Ask(title, "Add a shortcut on the desktop?", MB_ICONQUESTION) == IDYES))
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

            if (!quiet && !Has("/nolaunch") &&
                Ask(title, $"{AppName} {Version} is installed.\n\nStart it now?", MB_ICONINFORMATION) == IDYES)
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true });
            return 0;
        }
        catch (Exception ex)
        {
            if (!quiet) Show(title, "The installation failed:\n\n" + ex.Message, MB_OK | MB_ICONERROR);
            else Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    /// <summary>Unpacks the app; removes what the previous install put there and this one no longer has.</summary>
    static long Install(Stream payload, string dir)
    {
        Directory.CreateDirectory(dir);
        var manifest = Path.Combine(dir, Manifest);
        var old = File.Exists(manifest) ? File.ReadAllLines(manifest).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var now = new List<string>();
        long bytes = 0;
        // one solid tar, Brotli-compressed (tools/pack)
        using (var brotli = new BrotliStream(payload, CompressionMode.Decompress))
        using (var tar = new TarReader(brotli))
        {
            while (tar.GetNextEntry() is { } e)
            {
                if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || e.DataStream == null) continue;
                var rel = e.Name.Replace('/', '\\');
                var to = Path.GetFullPath(Path.Combine(dir, rel));
                if (!to.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue; // never outside the folder
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using (var f = File.Create(to)) e.DataStream.CopyTo(f);
                now.Add(rel);
                bytes += e.Length;
            }
        }
        foreach (var rel in old.Except(now, StringComparer.OrdinalIgnoreCase))
        {
            var f = Path.Combine(dir, rel);
            try { if (File.Exists(f)) File.Delete(f); } catch { /* in use or gone: left */ }
        }
        File.WriteAllLines(manifest, now);
        return bytes;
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
        sb.AppendLine("choice /c YN /m \"Uninstall\"");
        sb.AppendLine("if errorlevel 2 exit /b 1");
        foreach (var l in links) sb.AppendLine($"del \"{Esc(l)}\" >nul 2>&1");
        if (registry) sb.AppendLine($"reg delete \"HKCU\\{UninstallKey}\" /f >nul 2>&1");
        sb.AppendLine("cd /d \"%TEMP%\"");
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

    // --- message boxes ---
    const uint MB_OK = 0, MB_YESNO = 4, MB_RETRYCANCEL = 5, MB_ICONERROR = 0x10, MB_ICONQUESTION = 0x20, MB_ICONWARNING = 0x30,
        MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000;
    const int IDYES = 6, IDRETRY = 4;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    static int Show(string title, string text, uint type) => MessageBoxW(IntPtr.Zero, text, title, type | MB_SETFOREGROUND);
    static int Ask(string title, string text, uint icon) => Show(title, text, MB_YESNO | icon);
}
