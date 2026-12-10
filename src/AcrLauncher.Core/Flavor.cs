namespace AcrLauncher.Core;

/// <summary>
/// Which launcher this build is. ACR Launcher Prototype (built with -p:Flavor=Prototype, PROTOTYPE) carries test
/// versions of future features: the Car Tuner page and the bundled UE4SS probes. The experimental pages (Rally,
/// Pacenotes, Devices) are something else: every build has them.
/// </summary>
public static class Flavor
{
#if PROTOTYPE
    public const bool IsPrototype = true;
#else
    public const bool IsPrototype = false;
#endif
}
