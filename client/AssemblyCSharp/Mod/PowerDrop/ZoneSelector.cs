#nullable disable
using System.Collections.Generic;

namespace AutoGiamSM.ClientMod
{
    public sealed class ZoneSelectionResult
    {
        public bool Found;
        public int ZoneId = -1;
        public int NumPlayers;
        public int MaxPlayers;
        public bool IsEmptyZone;
    }

    public sealed class ZoneSelector
    {
        public const long DefaultSwitchCooldownMs = 5500L;
        public const long DefaultBlacklistMs = 15000L;

        private readonly Dictionary<int, long> _blacklistUntilMs = new Dictionary<int, long>();

        public void BlacklistZone(int zoneId, long nowMs, long durationMs = DefaultBlacklistMs)
        {
            if (zoneId < 0) return;
            long until = nowMs + (durationMs > 0 ? durationMs : DefaultBlacklistMs);
            _blacklistUntilMs[zoneId] = until;
        }

        public bool IsBlacklisted(int zoneId, long nowMs)
        {
            long until;
            if (!_blacklistUntilMs.TryGetValue(zoneId, out until))
            {
                return false;
            }
            if (nowMs >= until)
            {
                _blacklistUntilMs.Remove(zoneId);
                return false;
            }
            return true;
        }

        public void ClearBlacklist()
        {
            _blacklistUntilMs.Clear();
        }

        public void PruneExpired(long nowMs)
        {
            List<int> expired = new List<int>();
            foreach (KeyValuePair<int, long> kv in _blacklistUntilMs)
            {
                if (nowMs >= kv.Value)
                {
                    expired.Add(kv.Key);
                }
            }
            for (int i = 0; i < expired.Count; i++)
            {
                _blacklistUntilMs.Remove(expired[i]);
            }
        }

        public static int CountValidZones(int[] zones, int[] maxPlayers)
        {
            if (zones == null || maxPlayers == null) return 0;
            int len = zones.Length < maxPlayers.Length ? zones.Length : maxPlayers.Length;
            int count = 0;
            for (int i = 0; i < len; i++)
            {
                if (maxPlayers[i] > 0) count++;
            }
            return count;
        }

        public static bool ShouldSwitchZone(
            int otherPlayers,
            int maxOtherPlayers,
            long nowMs,
            long lastZoneChangeMs,
            long cooldownMs = DefaultSwitchCooldownMs)
        {
            if (otherPlayers <= maxOtherPlayers) return false;
            if (lastZoneChangeMs <= 0) return true;
            if (nowMs < lastZoneChangeMs) return true;
            return (nowMs - lastZoneChangeMs) >= cooldownMs;
        }

        public ZoneSelectionResult SelectBestZone(
            int[] zones,
            int[] numPlayers,
            int[] maxPlayers,
            int currentZone,
            long nowMs)
        {
            ZoneSelectionResult result = new ZoneSelectionResult();
            if (zones == null || numPlayers == null || maxPlayers == null)
            {
                return result;
            }

            PruneExpired(nowMs);

            int len = zones.Length;
            if (numPlayers.Length < len) len = numPlayers.Length;
            if (maxPlayers.Length < len) len = maxPlayers.Length;

            int bestEmptyZone = -1;
            int bestEmptyMax = 0;

            int bestQuietZone = -1;
            int bestQuietPlayers = int.MaxValue;
            int bestQuietMax = 0;

            for (int i = 0; i < len; i++)
            {
                int z = zones[i];
                int maxP = maxPlayers[i];
                int curP = numPlayers[i];

                if (maxP <= 0) continue;
                if (z == currentZone) continue;
                if (IsBlacklisted(z, nowMs)) continue;
                if (curP >= maxP) continue;

                if (curP == 0)
                {
                    if (bestEmptyZone < 0 || z < bestEmptyZone)
                    {
                        bestEmptyZone = z;
                        bestEmptyMax = maxP;
                    }
                }
                else
                {
                    if (curP < bestQuietPlayers || (curP == bestQuietPlayers && (bestQuietZone < 0 || z < bestQuietZone)))
                    {
                        bestQuietZone = z;
                        bestQuietPlayers = curP;
                        bestQuietMax = maxP;
                    }
                }
            }

            if (bestEmptyZone >= 0)
            {
                result.Found = true;
                result.ZoneId = bestEmptyZone;
                result.NumPlayers = 0;
                result.MaxPlayers = bestEmptyMax;
                result.IsEmptyZone = true;
                return result;
            }

            if (bestQuietZone >= 0)
            {
                result.Found = true;
                result.ZoneId = bestQuietZone;
                result.NumPlayers = bestQuietPlayers;
                result.MaxPlayers = bestQuietMax;
                result.IsEmptyZone = false;
                return result;
            }

            return result;
        }
    }
}
