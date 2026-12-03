namespace AutoGiamSM.ClientMod
{
    public sealed class AutomationSnapshot
    {
        public string StateName = "Idle";
        public string StateShortLabel = "Cho";
        public string StatusCode = "IDLE";
        public string StatusText = "Chờ (Tắt Auto)";
        public long InitialPower;
        public long CurrentPower;
        public long ReducedPower;
        public long LastDrop;
        public int DeathCount;
        public long DropPerMin;
        public int OtherPlayers;
        public bool HealReady;
        public int HealCdMs;
    }

    public interface IPowerDropAutomation
    {
        void OnGameUpdate();
        void OnMapLoaded();
        void OnMapTransReceived();
        void OnZoneDataReceived();
        bool OnFriendListReceived();
        void OnPlayerDied(long newPower);
        void OnPowerChanged(long newPower);
        void OnAttackedByPlayer(int attackerCharId);
        void OnSystemMessage(string text);
        bool OnTransportShow();
        bool OnTeleportDepart(sbyte kind);
        bool OnTeleportArrive(sbyte teleportType);
        bool TrySkipTeleportPod(Teleport tp);
        bool OnChatCommand(string text);

        void OnDisconnected();
        void OnConfigUpdated();
        void OnPartySync(
            int targetMapId,
            int targetZoneId,
            int anchorCharId,
            string anchorUsername,
            string anchorCharName,
            int anchorMapId,
            int anchorZoneId,
            int[] kepCharIds,
            int readyKepCount,
            int victimCharId,
            string victimUsername,
            string victimCharName,
            bool victimDead,
            int victimX,
            int victimY,
            string reviveAssigneeId,
            int[] victimCharIds,
            string[] victimNames,
            int[] allyCharIds,
            string[] allyNames);
        void SetAutoEnabled(bool enabled, string source);
        void ResetStats();
        void GoToMap(int mapId);
        AutomationSnapshot GetSnapshot();
    }

    internal sealed class NullPowerDropAutomation : IPowerDropAutomation
    {
        public void OnGameUpdate() { }
        public void OnMapLoaded() { }
        public void OnMapTransReceived() { }
        public void OnZoneDataReceived() { }
        public bool OnFriendListReceived() { return false; }
        public void OnPlayerDied(long newPower) { }
        public void OnPowerChanged(long newPower) { }
        public void OnAttackedByPlayer(int attackerCharId) { }
        public void OnSystemMessage(string text) { }
        public bool OnTransportShow() { return false; }
        public bool OnTeleportDepart(sbyte kind) { return false; }
        public bool OnTeleportArrive(sbyte teleportType) { return false; }
        public bool TrySkipTeleportPod(Teleport tp) { return false; }
        public bool OnChatCommand(string text) { return false; }
        public void OnDisconnected() { }
        public void OnConfigUpdated() { }
        public void OnPartySync(
            int targetMapId,
            int targetZoneId,
            int anchorCharId,
            string anchorUsername,
            string anchorCharName,
            int anchorMapId,
            int anchorZoneId,
            int[] kepCharIds,
            int readyKepCount,
            int victimCharId,
            string victimUsername,
            string victimCharName,
            bool victimDead,
            int victimX,
            int victimY,
            string reviveAssigneeId,
            int[] victimCharIds,
            string[] victimNames,
            int[] allyCharIds,
            string[] allyNames) { }
        public void SetAutoEnabled(bool enabled, string source) { ModConfig.AutoEnabled = enabled; }
        public void ResetStats() { }
        public void GoToMap(int mapId) { }

        public AutomationSnapshot GetSnapshot()
        {
            Char me = Char.myCharz();
            long p = (me != null && me.cPower > 0) ? me.cPower : 0;
            return new AutomationSnapshot
            {
                StateName = "Idle",
                StateShortLabel = "San sang",
                StatusCode = ModConfig.AutoEnabled ? "IN_GAME_WAIT" : "IDLE",
                StatusText = ModConfig.AutoEnabled ? "Đã vào game (chờ kích hoạt Auto)" : "Đã vào game (Tắt Auto)",
                InitialPower = p,
                CurrentPower = p
            };
        }
    }
}
