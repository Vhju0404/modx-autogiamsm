using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Mod.PowerDrop;

public sealed class PowerDropConfig
{
    public string Role = "victim"; // "victim" | "kep"
    public bool AutoEnabled = true;
    public int TargetMapId = 92;
    public int TargetZoneId = 5;

    public bool AutoMobSpot = true;
    public int KepX;
    public int KepY;
    public string KepAntiAfkMode = "wiggle"; // wiggle | jump | none
    public bool KepAutoEatBean = true;
    public bool KepAutoAskClanBean = true;
    public bool KepUseYardat;
    public bool KepUseInvisible = true;
    public bool KepFastFuture;

    public string VictimMode = "kep_revive"; // kep_revive | home_tele
    public string ReviveTarget = "char";     // char | pet | both
    public long TargetPower;
    public int VictimX;
    public int VictimY;
    public bool VictimHugMobIfIdle = true;
    public bool VictimUseYardat = true;
    public bool VictimAutoPickGold = true;
    public int VictimFallbackHomeSec = 45;
    public bool UseCapsule = true;
    public bool FastFutureShip;

    public bool BossDodgeEnabled = true;
    public bool AutoCaptchaEnabled = true;
    public bool BlackScreen;
    public bool ReduceGfx;
    public int MapDelayMs = 220;
    public int TargetFps = 35;
    public float GameSpeed = 2.0f;
    public bool ShowHud = true;
    public bool PrivacyMode;
    public int WinW;
    public int WinH;

    public bool IsKepRole => NormalizeRole(Role) == "kep";
    public bool IsHomeTeleMode => string.Equals(VictimMode, "home_tele", StringComparison.OrdinalIgnoreCase);
    public bool IsPetReviveEnabled => !IsHomeTeleMode && (string.Equals(ReviveTarget, "pet", StringComparison.OrdinalIgnoreCase) || string.Equals(ReviveTarget, "both", StringComparison.OrdinalIgnoreCase));

    public static string NormalizeRole(string role)
    {
        if (string.IsNullOrEmpty(role)) return "victim";
        string r = role.Trim().ToLowerInvariant();
        return (r == "kep" || r == "pem" || r == "buff" || r == "namek") ? "kep" : "victim";
    }

    public void ApplyFromJson(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return;
        Role = NormalizeRole(GetStr(el, "role", Role));
        TargetMapId = GetInt(el, "target_map", TargetMapId);
        TargetZoneId = GetInt(el, "target_zone", TargetZoneId);
        AutoMobSpot = GetBool(el, "auto_mob_spot", AutoMobSpot);
        KepX = GetInt(el, "kep_x", KepX);
        KepY = GetInt(el, "kep_y", KepY);
        KepAntiAfkMode = GetStr(el, "kep_anti_afk", KepAntiAfkMode);
        KepAutoEatBean = GetBool(el, "kep_auto_bean", KepAutoEatBean);
        KepAutoAskClanBean = GetBool(el, "kep_ask_bean", KepAutoAskClanBean);
        KepUseYardat = GetBool(el, "kep_use_yardat", KepUseYardat);
        KepUseInvisible = GetBool(el, "kep_use_invisible", KepUseInvisible);
        KepFastFuture = GetBool(el, "kep_fast_future", KepFastFuture);
        VictimMode = GetStr(el, "victim_mode", VictimMode);
        ReviveTarget = GetStr(el, "revive_target", ReviveTarget);
        VictimX = GetInt(el, "victim_x", VictimX);
        VictimY = GetInt(el, "victim_y", VictimY);
        VictimHugMobIfIdle = GetBool(el, "victim_hug_mob", VictimHugMobIfIdle);
        VictimUseYardat = GetBool(el, "victim_use_yardat", VictimUseYardat);
        VictimAutoPickGold = GetBool(el, "victim_pick_gold", VictimAutoPickGold);
        VictimFallbackHomeSec = GetInt(el, "victim_fallback_sec", VictimFallbackHomeSec);
        TargetPower = GetLong(el, "target_power", TargetPower);
        FastFutureShip = GetBool(el, "fast_future", FastFutureShip);
        UseCapsule = GetBool(el, "use_capsule", UseCapsule);
        AutoCaptchaEnabled = GetBool(el, "auto_captcha", AutoCaptchaEnabled);
        BossDodgeEnabled = GetBool(el, "boss_dodge", BossDodgeEnabled);
        BlackScreen = GetBool(el, "black_screen", BlackScreen);
        ReduceGfx = GetBool(el, "reduce_gfx", ReduceGfx);
        MapDelayMs = GetInt(el, "map_delay", MapDelayMs);
        TargetFps = GetInt(el, "fps", TargetFps);
        GameSpeed = GetFloat(el, "game_speed", GameSpeed);
        ShowHud = GetBool(el, "show_hud", ShowHud);
        PrivacyMode = GetBool(el, "privacy_mode", PrivacyMode);
        WinW = GetInt(el, "win_w", WinW);
        WinH = GetInt(el, "win_h", WinH);
    }

    private static string GetStr(JsonElement e, string k, string d) =>
        e.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? (v.GetString() ?? d) : v.ToString()) : d;
    private static int GetInt(JsonElement e, string k, int d) =>
        e.TryGetProperty(k, out var v) && (v.TryGetInt32(out int n) || int.TryParse(v.ToString(), out n)) ? n : d;
    private static long GetLong(JsonElement e, string k, long d) =>
        e.TryGetProperty(k, out var v) && (v.TryGetInt64(out long n) || long.TryParse(v.ToString(), out n)) ? n : d;
    private static float GetFloat(JsonElement e, string k, float d) =>
        e.TryGetProperty(k, out var v) && (v.TryGetSingle(out float n) || float.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out n)) ? n : d;
    private static bool GetBool(JsonElement e, string k, bool d) =>
        e.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && bool.TryParse(v.ToString(), out bool b) ? b : d)) : d;
}

public sealed class PartySyncState
{
    private readonly object _sync = new();
    private readonly HashSet<int> _victimCharIds = new();
    private readonly HashSet<string> _victimNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _allyCharIds = new();
    private readonly HashSet<string> _allyNames = new(StringComparer.OrdinalIgnoreCase);

    public int TargetMapId { get; private set; } = 92;
    public int TargetZoneId { get; private set; } = 5;
    public int AnchorCharId { get; private set; }
    public int AnchorMapId { get; private set; } = -1;
    public int AnchorZoneId { get; private set; } = -1;
    public bool AnchorReady { get; private set; }
    public bool HasActiveKep { get; private set; }
    public int ReadyKepCount { get; private set; }
    public bool VictimPetDead { get; private set; }
    public string ReviveTarget { get; private set; } = "char";
    public string ReviveAssigneeId { get; private set; } = "";
    private int[] _kepCharIds = Array.Empty<int>();

    public int[] GetKepCharIds()
    {
        lock (_sync)
        {
            var copy = new int[_kepCharIds.Length];
            Array.Copy(_kepCharIds, copy, _kepCharIds.Length);
            return copy;
        }
    }

    public bool IsAssignedReviver(string myAccountId)
    {
        if (string.IsNullOrEmpty(myAccountId)) return false;
        lock (_sync) return string.Equals(ReviveAssigneeId, myAccountId, StringComparison.OrdinalIgnoreCase);
    }

    public bool HasAnchorInTargetZone(int mapId, int zoneId)
    {
        lock (_sync) return AnchorCharId > 0 && AnchorMapId == mapId && AnchorZoneId == zoneId;
    }

    public bool HasAnchorReadyInTargetZone(int mapId, int zoneId)
    {
        lock (_sync) return AnchorCharId > 0 && AnchorMapId == mapId && AnchorZoneId == zoneId && AnchorReady;
    }

    public void ApplyFromJson(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return;
        lock (_sync)
        {
            if (el.TryGetProperty("target_map_id", out var tm) && tm.TryGetInt32(out int tmv) && tmv >= 0) TargetMapId = tmv;
            if (el.TryGetProperty("target_zone_id", out var tz) && tz.TryGetInt32(out int tzv) && tzv >= 0) TargetZoneId = tzv;
            AnchorCharId = el.TryGetProperty("anchor_char_id", out var ac) && ac.TryGetInt32(out int acv) ? acv : 0;
            AnchorMapId = el.TryGetProperty("anchor_map_id", out var am) && am.TryGetInt32(out int amv) ? amv : -1;
            AnchorZoneId = el.TryGetProperty("anchor_zone_id", out var az) && az.TryGetInt32(out int azv) ? azv : -1;
            AnchorReady = el.TryGetProperty("anchor_ready", out var ar) && ar.ValueKind == JsonValueKind.True;
            HasActiveKep = el.TryGetProperty("has_active_kep", out var hk) && hk.ValueKind == JsonValueKind.True;
            ReadyKepCount = el.TryGetProperty("ready_kep_count", out var rk) && rk.TryGetInt32(out int rkv) ? rkv : 0;
            VictimPetDead = el.TryGetProperty("victim_pet_dead", out var vpd) && vpd.ValueKind == JsonValueKind.True;
            if (el.TryGetProperty("revive_target", out var rt) && rt.ValueKind == JsonValueKind.String)
                ReviveTarget = rt.GetString() ?? "char";
            ReviveAssigneeId = el.TryGetProperty("revive_assignee_id", out var ra) ? (ra.GetString() ?? "") : "";
            _kepCharIds = ReadIntArr(el, "kep_char_ids");

            _victimCharIds.Clear();
            if (el.TryGetProperty("victim_char_id", out var vc) && vc.TryGetInt32(out int vcv) && vcv > 0) _victimCharIds.Add(vcv);
            foreach (int id in ReadIntArr(el, "victim_char_ids")) if (id > 0) _victimCharIds.Add(id);

            _victimNames.Clear();
            AddName(_victimNames, el, "victim_username");
            AddName(_victimNames, el, "victim_char_name");
            foreach (string s in ReadStrArr(el, "victim_names")) if (!string.IsNullOrEmpty(s)) _victimNames.Add(s.Trim());

            _allyCharIds.Clear();
            if (AnchorCharId > 0) _allyCharIds.Add(AnchorCharId);
            foreach (int id in _victimCharIds) _allyCharIds.Add(id);
            foreach (int id in ReadIntArr(el, "ally_char_ids")) if (id > 0) _allyCharIds.Add(id);

            _allyNames.Clear();
            AddName(_allyNames, el, "anchor_username");
            AddName(_allyNames, el, "anchor_char_name");
            foreach (string s in _victimNames) _allyNames.Add(s);
            foreach (string s in ReadStrArr(el, "ally_names")) if (!string.IsNullOrEmpty(s)) _allyNames.Add(s.Trim());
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
                return _victimNames.Contains(charName.Trim()) || _victimNames.Contains(clean);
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
                return _allyNames.Contains(charName.Trim()) || _allyNames.Contains(clean);
            }
            return false;
        }
    }

    public static string StripClanTag(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        string s = name.Trim();
        if (s.Length > 2 && s[0] == '[')
        {
            int close = s.IndexOf(']');
            if (close > 0 && close + 1 < s.Length) return s.Substring(close + 1).Trim();
        }
        return s;
    }

    private static void AddName(HashSet<string> set, JsonElement el, string key)
    {
        if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
        {
            string s = v.GetString();
            if (!string.IsNullOrEmpty(s))
            {
                string trimmed = s.Trim();
                set.Add(trimmed);
                string clean = StripClanTag(trimmed);
                if (!string.IsNullOrEmpty(clean)) set.Add(clean);
            }
        }
    }

    private static int[] ReadIntArr(JsonElement el, string key)
    {
        if (!el.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return Array.Empty<int>();
        var list = new List<int>();
        foreach (var it in arr.EnumerateArray()) if (it.TryGetInt32(out int v)) list.Add(v);
        return list.ToArray();
    }

    private static string[] ReadStrArr(JsonElement el, string key)
    {
        if (!el.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var it in arr.EnumerateArray()) if (it.ValueKind == JsonValueKind.String) list.Add(it.GetString() ?? "");
        return list.ToArray();
    }
}

public sealed class PowerTracker
{
    public long InitialPower { get; private set; }
    public long CurrentPower { get; private set; }
    public long ReducedPower { get; private set; }
    public long LastDrop { get; private set; }
    public int DeathCount { get; private set; }
    public long SessionStartMs { get; private set; }

    public void OnPowerObserved(long newPower, long nowMs)
    {
        if (newPower <= 0) return;
        if (InitialPower <= 0)
        {
            InitialPower = newPower;
            CurrentPower = newPower;
            if (SessionStartMs <= 0) SessionStartMs = nowMs;
            return;
        }
        if (newPower < CurrentPower)
        {
            long delta = CurrentPower - newPower;
            LastDrop = delta;
            ReducedPower += delta;
        }
        CurrentPower = newPower;
    }

    public void OnPlayerDied(long newPower, long nowMs)
    {
        DeathCount++;
        OnPowerObserved(newPower, nowMs);
    }

    public long GetDropPerMin(long nowMs)
    {
        if (ReducedPower <= 0 || SessionStartMs <= 0 || nowMs <= SessionStartMs) return 0;
        double elapsed = System.Math.Max(1000.0, (double)(nowMs - SessionStartMs));
        double rate = (double)ReducedPower * 60000.0 / elapsed;
        return rate >= long.MaxValue ? long.MaxValue : (long)System.Math.Round(rate);
    }

    public bool HasReachedTarget(long targetPower) => targetPower > 0 && CurrentPower > 0 && CurrentPower <= targetPower;

    public void Reset(long curPower, long nowMs)
    {
        long valid = curPower > 0 ? curPower : 0;
        InitialPower = valid;
        CurrentPower = valid;
        ReducedPower = 0;
        LastDrop = 0;
        DeathCount = 0;
        SessionStartMs = valid > 0 ? nowMs : 0;
    }
}
