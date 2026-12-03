#nullable disable
using System;

namespace AutoGiamSM.ClientMod
{
    public sealed class PowerTracker
    {
        public long InitialPower { get; private set; }
        public long CurrentPower { get; private set; }
        public long ReducedPower { get; private set; }
        public long LastDrop { get; private set; }
        public int DeathCount { get; private set; }
        public long SessionStartMs { get; private set; }
        public long LastPowerUpdateMs { get; private set; }

        public void OnPowerObserved(long newPower, long nowMs)
        {
            if (newPower <= 0)
            {
                return;
            }

            if (InitialPower <= 0)
            {
                InitialPower = newPower;
                CurrentPower = newPower;
                if (SessionStartMs <= 0)
                {
                    SessionStartMs = nowMs;
                }
                LastPowerUpdateMs = nowMs;
                return;
            }

            if (newPower < CurrentPower)
            {
                long delta = CurrentPower - newPower;
                LastDrop = delta;
                ReducedPower += delta;
            }

            CurrentPower = newPower;
            LastPowerUpdateMs = nowMs;
        }

        public void OnPlayerDied(long newPower, long nowMs)
        {
            DeathCount++;
            OnPowerObserved(newPower, nowMs);
        }

        public long GetDropPerMin(long nowMs)
        {
            if (ReducedPower <= 0 || SessionStartMs <= 0 || nowMs <= SessionStartMs)
            {
                return 0;
            }

            double elapsedMs = (double)(nowMs - SessionStartMs);
            if (elapsedMs < 1000.0)
            {
                elapsedMs = 1000.0;
            }

            double rate = (double)ReducedPower * 60000.0 / elapsedMs;
            if (rate >= (double)long.MaxValue)
            {
                return long.MaxValue;
            }
            return (long)System.Math.Round(rate);
        }

        public bool HasReachedTarget(long targetPower)
        {
            return targetPower > 0 && CurrentPower > 0 && CurrentPower <= targetPower;
        }

        public void OnDisconnected()
        {
            // Intentionally preserve InitialPower, ReducedPower, LastDrop, DeathCount, and SessionStartMs across reconnects.
        }

        public void Reset(long currentPower, long nowMs)
        {
            long validPower = currentPower > 0 ? currentPower : 0;
            InitialPower = validPower;
            CurrentPower = validPower;
            ReducedPower = 0;
            LastDrop = 0;
            DeathCount = 0;
            SessionStartMs = validPower > 0 ? nowMs : 0;
            LastPowerUpdateMs = validPower > 0 ? nowMs : 0;
        }
    }
}
