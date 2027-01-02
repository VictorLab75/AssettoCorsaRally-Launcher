namespace AcrLauncher.Core;

public sealed partial record CarStudioPackage
{
    /// <summary>The Car Studio this launcher downloads (written by tools\pack-carstudio.ps1).</summary>
    public static readonly CarStudioPackage Current = new("1", 258615523, "6691849e069e3f680212993ca50bd391fb1e99e24a9059dfbcbe32bbb88e7633", 436505931);
}
