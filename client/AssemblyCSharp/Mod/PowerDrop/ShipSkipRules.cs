#nullable disable
namespace AutoGiamSM.ClientMod
{
    public static class ShipSkipRules
    {
        public static bool ShouldSkipDepart(sbyte b37)
        {
            return b37 != 0 && b37 != 2;
        }

        public static bool ShouldSkipArrive(sbyte teleportType)
        {
            return teleportType != 0 && teleportType != 2;
        }

        public static bool ShouldSkipPod(bool isMe)
        {
            return isMe;
        }

        public static bool ShouldFastFutureShip(int transportType, bool fastFutureEnabled, int luongCount)
        {
            return transportType == 0 && fastFutureEnabled && luongCount > 0;
        }
    }
}
