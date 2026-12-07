using Mod.Core;
using Mod.PowerDrop;
using ModKit;

namespace Mod;

public static class ModRegistry
{
    public static void RegisterSelfTests()
    {
        ModSelfTest.ExtraPluginTests = PowerDropSelfTest.Run;
    }

    public static void RegisterAll()
    {
        ModSelfTest.ExtraPluginTests = PowerDropSelfTest.Run;
        ModHost.Register(SessionGuard.Instance);
        ModHost.Register(CaptchaSender.Instance);
        ModHost.Register(MapRouter.Instance);
        ModHost.Register(PowerDropPlugin.Instance);
        ModHost.Register(DevPilot.Instance);
    }
}
