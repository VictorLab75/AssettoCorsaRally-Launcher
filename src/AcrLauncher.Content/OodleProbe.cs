using System.Diagnostics;
using System.Runtime.InteropServices;
using AcrLauncher.Core;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;

namespace AcrLauncher.Content;

/// <summary>
/// Tries an Oodle runtime in a process of its own first. The search takes the DLLs other installed games ship, and one
/// that crashes while it loads or unpacks takes the whole launcher with it: no exception, nothing logged. Here only
/// the trial closes, and the search goes on with the next one.
/// </summary>
public static class OodleProbe
{
    public const string Arg = "--try-oodle";
    const int Works = 0, DoesNot = 1;

    /// <summary>The program that answers <see cref="Arg"/> (its Main calls <see cref="Answer"/>); null: no trial.</summary>
    public static string? Exe { get; set; }

    /// <summary>For Main: true when this process is a trial (its exit code is set).</summary>
    public static bool Answer(string[] args)
    {
        var i = Array.IndexOf(args, Arg);
        if (i < 0) return false;
        Environment.ExitCode = DoesNot;
        if (i + 2 >= args.Length) return true;
        if (OperatingSystem.IsWindows()) SetErrorMode(0x8003); // no Windows message box for a DLL that crashes
        try { if (Unpacks(args[i + 1], args[i + 2])) Environment.ExitCode = Works; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        return true;
    }

    /// <summary>Loads the runtime and unpacks one of the game's own files with it.</summary>
    static bool Unpacks(string dll, string paksDir)
    {
        if (!ContentReader.TryInitOodle(dll, out _)) return false;
        using var p = new DefaultFileProvider(paksDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(paksDir, "*.utoc", SearchOption.TopDirectoryOnly))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f))) p.RegisterVfs(f);
        p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        p.PostMount();
        return p.TrySaveAsset("acr/Content/Data/Database/Main/TrackSelection/DT_TracksVariants.uasset", out var data) && data.Length > 0;
    }

    /// <summary>Whether a runtime can be used here; <paramref name="why"/> says why not.</summary>
    public static bool Safe(string dll, string paksDir, out string why)
    {
        why = "";
        if (Exe == null) return true;
        try
        {
            var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { Arg, dll, paksDir }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return true;
            if (!p.WaitForExit(30_000))
            {
                try { p.Kill(true); } catch { }
                why = "no answer after 30 s";
                return false;
            }
            why = p.ExitCode == DoesNot ? "it can't unpack the game's files" : $"it crashed, code 0x{p.ExitCode:X8}";
            return p.ExitCode == Works;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return true; } // no trial possible: as before
    }

    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
}
