using System;
using System.Collections.Generic;

namespace AutoGiamSM.ClientMod
{
    public sealed class PartySyncState
    {
        public const string RoleVictim = "victim";
        public const string RoleKep = "kep";

        private readonly object _sync = new object();
        private readonly HashSet<int> _victimCharIds = new HashSet<int>();
        private readonly HashSet<string> _victimNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _allyCharIds = new HashSet<int>();
        private readonly HashSet<string> _allyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private int _targetMapId = 92;
        private int _targetZoneId = 5;
        private int _anchorCharId;
        private string _anchorUsername = string.Empty;
        private string _anchorCharName = string.Empty;
        private int _anchorMapId = -1;
        private int _anchorZoneId = -1;
        private int[] _kepCharIds = new int[0];
        private int _readyKepCount;

        private int _victimCharId;
        private string _victimUsername = string.Empty;
        private string _victimCharName = string.Empty;
        private bool _victimDead;
        private int _victimX;
        private int _victimY;
        private string _reviveAssigneeId = string.Empty;
        private long _updatedAtMs;

        public static string NormalizeRole(string role)
        {
            if (!string.IsNullOrEmpty(role))
            {
                string r = role.Trim().ToLowerInvariant();
                if (r == RoleKep || r == "pem" || r == "buff" || r == "namek")
                {
                    return RoleKep;
                }
            }
            return RoleVictim;
        }

        public int TargetMapId { get { lock (_sync) { return _targetMapId; } } }
        public int TargetZoneId { get { lock (_sync) { return _targetZoneId; } } }
        public int AnchorCharId { get { lock (_sync) { return _anchorCharId; } } }
        public string AnchorUsername { get { lock (_sync) { return _anchorUsername; } } }
        public string AnchorCharName { get { lock (_sync) { return _anchorCharName; } } }
        public int AnchorMapId { get { lock (_sync) { return _anchorMapId; } } }
        public int AnchorZoneId { get { lock (_sync) { return _anchorZoneId; } } }
        public int ReadyKepCount { get { lock (_sync) { return _readyKepCount; } } }
        public int[] GetKepCharIds()
        {
            lock (_sync)
            {
                int[] copy = new int[_kepCharIds.Length];
                Array.Copy(_kepCharIds, copy, _kepCharIds.Length);
                return copy;
            }
        }

        public int VictimCharId { get { lock (_sync) { return _victimCharId; } } }
        public string VictimUsername { get { lock (_sync) { return _victimUsername; } } }
        public string VictimCharName { get { lock (_sync) { return _victimCharName; } } }
        public bool VictimDead { get { lock (_sync) { return _victimDead; } } }
        public int VictimX { get { lock (_sync) { return _victimX; } } }
        public int VictimY { get { lock (_sync) { return _victimY; } } }
        public string ReviveAssigneeId { get { lock (_sync) { return _reviveAssigneeId; } } }
        public long UpdatedAtMs { get { lock (_sync) { return _updatedAtMs; } } }

        public bool IsAssignedReviver(string myAccountId)
        {
            if (string.IsNullOrEmpty(myAccountId)) return false;
            lock (_sync)
            {
                return !string.IsNullOrEmpty(_reviveAssigneeId) &&
                       string.Equals(_reviveAssigneeId, myAccountId, StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool HasAnchorInTargetZone(int mapId, int zoneId)
        {
            lock (_sync)
            {
                return _anchorCharId > 0 && _anchorMapId == mapId && _anchorZoneId == zoneId;
            }
        }

        public void ApplySync(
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
            string[] allyNames,
            long nowMs)
        {
            lock (_sync)
            {
                if (targetMapId >= 0) _targetMapId = targetMapId;
                if (targetZoneId >= 0) _targetZoneId = targetZoneId;
                _anchorCharId = anchorCharId;
                _anchorUsername = anchorUsername ?? string.Empty;
                _anchorCharName = anchorCharName ?? string.Empty;
                _anchorMapId = anchorMapId;
                _anchorZoneId = anchorZoneId;
                _kepCharIds = kepCharIds != null ? kepCharIds : new int[0];
                _readyKepCount = readyKepCount;
                _victimCharId = victimCharId;
                _victimUsername = victimUsername ?? string.Empty;
                _victimCharName = victimCharName ?? string.Empty;
                _victimDead = victimDead;
                _victimX = victimX;
                _victimY = victimY;
                _reviveAssigneeId = reviveAssigneeId ?? string.Empty;
                _updatedAtMs = nowMs;

                _victimCharIds.Clear();
                if (victimCharId > 0) _victimCharIds.Add(victimCharId);
                if (victimCharIds != null)
                {
                    for (int i = 0; i < victimCharIds.Length; i++)
                    {
                        if (victimCharIds[i] > 0) _victimCharIds.Add(victimCharIds[i]);
                    }
                }

                _victimNames.Clear();
                if (!string.IsNullOrEmpty(_victimUsername)) _victimNames.Add(_victimUsername.Trim());
                if (!string.IsNullOrEmpty(_victimCharName)) _victimNames.Add(_victimCharName.Trim());
                if (victimNames != null)
                {
                    for (int i = 0; i < victimNames.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(victimNames[i])) _victimNames.Add(victimNames[i].Trim());
                    }
                }

                _allyCharIds.Clear();
                if (anchorCharId > 0) _allyCharIds.Add(anchorCharId);
                foreach (int vid in _victimCharIds) _allyCharIds.Add(vid);
                if (allyCharIds != null)
                {
                    for (int i = 0; i < allyCharIds.Length; i++)
                    {
                        if (allyCharIds[i] > 0) _allyCharIds.Add(allyCharIds[i]);
                    }
                }

                _allyNames.Clear();
                if (!string.IsNullOrEmpty(_anchorUsername)) _allyNames.Add(_anchorUsername.Trim());
                if (!string.IsNullOrEmpty(_anchorCharName)) _allyNames.Add(_anchorCharName.Trim());
                foreach (string vn in _victimNames) _allyNames.Add(vn);
                if (allyNames != null)
                {
                    for (int i = 0; i < allyNames.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(allyNames[i])) _allyNames.Add(allyNames[i].Trim());
                    }
                }
            }
        }

        public bool IsManagedVictim(int charId, string charName)
        {
            lock (_sync)
            {
                if (charId > 0 && _victimCharIds.Contains(charId)) return true;
                if (!string.IsNullOrEmpty(charName))
                {
                    string clean = StripClanTag(charName);
                    if (_victimNames.Contains(charName.Trim()) || _victimNames.Contains(clean)) return true;
                }
                return false;
            }
        }

        public bool IsManagedAlly(int charId, string charName)
        {
            lock (_sync)
            {
                if (charId > 0 && _allyCharIds.Contains(charId)) return true;
                if (!string.IsNullOrEmpty(charName))
                {
                    string clean = StripClanTag(charName);
                    if (_allyNames.Contains(charName.Trim()) || _allyNames.Contains(clean)) return true;
                }
                return false;
            }
        }

        public static string StripClanTag(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            string s = name.Trim();
            if (s.Length > 2 && s[0] == '[')
            {
                int close = s.IndexOf(']');
                if (close > 0 && close + 1 < s.Length)
                {
                    return s.Substring(close + 1).Trim();
                }
            }
            return s;
        }
    }
}
