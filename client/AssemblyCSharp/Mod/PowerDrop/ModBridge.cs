using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using LitJson;

namespace AutoGiamSM.ClientMod
{
    public static class ModBridge
    {
        private const int MaxInboundLineBytes = 65536;
        private const int MaxOutboundQueue = 64;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly object OutLock = new object();
        private static readonly Queue<string> OutboundQueue = new Queue<string>();

        private static volatile bool _running;
        private static volatile bool _connected;

        public static bool IsConnected { get { return _connected; } }
        private static Thread _workerThread;
        private static Thread _senderThread;
        private static TcpClient _client;
        private static NetworkStream _stream;
        private static int _pid;

        private static long _lastTelemetryMs;
        private static string _lastTelemetrySignature = string.Empty;

        public static void Start()
        {
            if (_running || !ModConfig.IsManaged || ModConfig.IpcPort <= 0) return;
            try { _pid = Process.GetCurrentProcess().Id; } catch { _pid = 0; }
            _running = true;

            _workerThread = new Thread(ReadLoop);
            _workerThread.IsBackground = true;
            _workerThread.Start();

            _senderThread = new Thread(WriteLoop);
            _senderThread.IsBackground = true;
            _senderThread.Start();
        }

        public static void Stop()
        {
            _running = false;
            _connected = false;
            lock (OutLock)
            {
                OutboundQueue.Clear();
                Monitor.PulseAll(OutLock);
            }
            CloseActiveClient();
        }

        public static void SendLog(string level, string message)
        {
            if (!_running || string.IsNullOrEmpty(message)) return;
            StringBuilder sb = new StringBuilder(256);
            JsonWriter w = new JsonWriter(sb);
            w.WriteObjectStart();
            w.WritePropertyName("type"); w.Write("log");
            w.WritePropertyName("account_id"); w.Write(ModConfig.AccountId);
            w.WritePropertyName("username"); w.Write(ModConfig.Username);
            w.WritePropertyName("level"); w.Write(string.IsNullOrEmpty(level) ? "INFO" : level);
            w.WritePropertyName("message"); w.Write(message);
            w.WriteObjectEnd();
            EnqueueLine(sb.ToString());
        }

        public static void SendCaptchaSolve(string requestId, string imgBase64, string hint)
        {
            if (!_running || string.IsNullOrEmpty(imgBase64)) return;
            StringBuilder sb = new StringBuilder(imgBase64.Length + 256);
            JsonWriter w = new JsonWriter(sb);
            w.WriteObjectStart();
            w.WritePropertyName("type"); w.Write("captcha_solve");
            w.WritePropertyName("account_id"); w.Write(ModConfig.AccountId);
            w.WritePropertyName("username"); w.Write(ModConfig.Username);
            w.WritePropertyName("request_id"); w.Write(requestId ?? string.Empty);
            w.WritePropertyName("image_b64"); w.Write(imgBase64);
            w.WritePropertyName("hint"); w.Write(hint ?? string.Empty);
            w.WriteObjectEnd();
            EnqueueLine(sb.ToString());
        }

        public static void SendServerMaint(string message)
        {
            if (!_running || string.IsNullOrEmpty(message)) return;
            StringBuilder sb = new StringBuilder(256);
            JsonWriter w = new JsonWriter(sb);
            w.WriteObjectStart();
            w.WritePropertyName("type"); w.Write("server_maint");
            w.WritePropertyName("account_id"); w.Write(ModConfig.AccountId);
            w.WritePropertyName("username"); w.Write(ModConfig.Username);
            w.WritePropertyName("message"); w.Write(message);
            w.WriteObjectEnd();
            EnqueueLine(sb.ToString());
        }

        public static void TickTelemetry()
        {
            if (!_running || !_connected) return;

            long now = mSystem.currentTimeMillis();
            bool onTransport = GameCanvas.currentScreen == TransportScr.instance && TransportScr.instance != null;
            bool inGame = GameCanvas.currentScreen == GameScr.instance && Char.myCharz() != null;
            AutomationSnapshot snap = ModHooks.Automation.GetSnapshot();
            string loginCode = ModLogin.StatusCode;
            bool fatalLoginNotice = string.Equals(loginCode, "CAPTCHA_PAUSED", StringComparison.Ordinal) ||
                                    string.Equals(loginCode, "FATAL_AUTH", StringComparison.Ordinal);
            bool useSnap = inGame && snap != null && !fatalLoginNotice;

            string stateName = onTransport ? "TravelFuture" : (useSnap ? snap.StateName : (fatalLoginNotice && inGame ? "Paused" : "Connecting"));
            string statusCode = onTransport ? "TRAVEL_FUTURE" : (useSnap ? snap.StatusCode : loginCode);
            string statusText = onTransport
                ? ("Đang bay tàu Tương Lai (" + TransportScr.instance.time + "/" + TransportScr.instance.maxTime + "s)...")
                : (useSnap ? snap.StatusText : ModLogin.StatusText);

            Char me = inGame ? Char.myCharz() : null;
            int mapId = inGame ? TileMap.mapID : -1;
            string mapName = inGame && TileMap.mapName != null ? TileMap.mapName : string.Empty;
            int zoneId = inGame ? TileMap.zoneID : -1;
            int otherPlayers = inGame && snap != null ? snap.OtherPlayers : 0;
            int charId = me != null ? me.charID : 0;
            string charName = me != null && me.cName != null ? me.cName : string.Empty;
            int posX = me != null ? me.cx : 0;
            int posY = me != null ? me.cy : 0;
            bool isDead = me != null && (me.meDead || me.cHP <= 0 || me.statusMe == 5 || me.statusMe == 14);
            bool healReady = snap != null && snap.HealReady;
            int healCdMs = snap != null ? snap.HealCdMs : 0;
            int cFlag = me != null ? me.cFlag : 0;
            int hp = me != null ? me.cHP : 0;
            int hpMax = me != null ? me.cHPFull : 0;
            int mp = me != null ? me.cMP : 0;
            int mpMax = me != null ? me.cMPFull : 0;
            int dam = me != null ? me.cDamFull : 0;
            int def = me != null ? me.cDefull : 0;
            int crit = me != null ? me.cCriticalFull : 0;
            long pot = me != null ? me.cTiemNang : 0;
            bool hasYardat = YardatHelper.HasAnyYardat(me);
            bool wearingYardat = YardatHelper.IsWearingYardat(me);
            long curPower = snap != null && snap.CurrentPower > 0 ? snap.CurrentPower : (me != null ? me.cPower : 0);
            long initPower = snap != null ? snap.InitialPower : 0;
            long redPower = snap != null ? snap.ReducedPower : 0;
            long lastDrop = snap != null ? snap.LastDrop : 0;
            int deathCount = snap != null ? snap.DeathCount : 0;
            long dropPerMin = snap != null ? snap.DropPerMin : 0;

            string sig = string.Concat(
                inGame ? "1" : "0", isDead ? "1" : "0", healReady ? "1" : "0",
                ModConfig.AutoEnabled ? "1" : "0", "|", statusCode, "|", statusText, "|",
                mapId.ToString(), "|", zoneId.ToString(), "|", posX.ToString(), ",", posY.ToString(), "|",
                hp.ToString(), "|", curPower.ToString(), "|", redPower.ToString(), "|", deathCount.ToString(), "|",
                ModConfig.Role);

            bool changed = sig != _lastTelemetrySignature;
            long minInterval = changed ? 200L : 1000L;
            if (now - _lastTelemetryMs < minInterval) return;

            _lastTelemetryMs = now;
            _lastTelemetrySignature = sig;

            StringBuilder sb = new StringBuilder(640);
            JsonWriter w = new JsonWriter(sb);
            w.WriteObjectStart();
            w.WritePropertyName("type"); w.Write("telemetry");
            w.WritePropertyName("account_id"); w.Write(ModConfig.AccountId);
            w.WritePropertyName("username"); w.Write(ModConfig.Username);
            w.WritePropertyName("role"); w.Write(ModConfig.Role);
            w.WritePropertyName("char_id"); w.Write(charId);
            w.WritePropertyName("char_name"); w.Write(charName);
            w.WritePropertyName("pos_x"); w.Write(posX);
            w.WritePropertyName("pos_y"); w.Write(posY);
            w.WritePropertyName("pid"); w.Write(_pid);
            w.WritePropertyName("in_game"); w.Write(inGame);
            w.WritePropertyName("is_dead"); w.Write(isDead);
            w.WritePropertyName("heal_ready"); w.Write(healReady);
            w.WritePropertyName("heal_cd_ms"); w.Write(healCdMs);
            w.WritePropertyName("auto_enabled"); w.Write(ModConfig.AutoEnabled);
            w.WritePropertyName("state"); w.Write(stateName);
            w.WritePropertyName("status_code"); w.Write(statusCode);
            w.WritePropertyName("status"); w.Write(statusText);
            w.WritePropertyName("map_id"); w.Write(mapId);
            w.WritePropertyName("map_name"); w.Write(mapName);
            w.WritePropertyName("zone_id"); w.Write(zoneId);
            w.WritePropertyName("other_players"); w.Write(otherPlayers);
            w.WritePropertyName("c_flag"); w.Write(cFlag);
            w.WritePropertyName("hp"); w.Write(hp);
            w.WritePropertyName("hp_max"); w.Write(hpMax);
            w.WritePropertyName("mp"); w.Write(mp);
            w.WritePropertyName("mp_max"); w.Write(mpMax);
            w.WritePropertyName("damage"); w.Write(dam);
            w.WritePropertyName("defense"); w.Write(def);
            w.WritePropertyName("crit"); w.Write(crit);
            w.WritePropertyName("potential"); w.Write(pot);
            w.WritePropertyName("has_yardat"); w.Write(hasYardat);
            w.WritePropertyName("wearing_yardat"); w.Write(wearingYardat);
            w.WritePropertyName("game_speed"); w.Write((double)ModConfig.GameSpeed);
            w.WritePropertyName("current_power"); w.Write(curPower);
            w.WritePropertyName("initial_power"); w.Write(initPower);
            w.WritePropertyName("reduced_power"); w.Write(redPower);
            w.WritePropertyName("last_drop"); w.Write(lastDrop);
            w.WritePropertyName("death_count"); w.Write(deathCount);
            w.WritePropertyName("drop_per_min"); w.Write(dropPerMin);
            w.WritePropertyName("target_power"); w.Write(ModConfig.TargetPower);
            w.WriteObjectEnd();
            EnqueueLine(sb.ToString());
        }

        private static void ReadLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient tcp = new TcpClient();
                    tcp.NoDelay = true;
                    tcp.Connect("127.0.0.1", ModConfig.IpcPort);
                    NetworkStream stream = tcp.GetStream();

                    _client = tcp;
                    _stream = stream;
                    _lastTelemetryMs = 0;
                    _lastTelemetrySignature = string.Empty;

                    SendHelloNow(stream);
                    lock (OutLock)
                    {
                        _connected = true;
                        Monitor.Pulse(OutLock);
                    }

                    byte[] lineBuf = new byte[MaxInboundLineBytes];
                    int lineLen = 0;
                    while (_running)
                    {
                        int b = stream.ReadByte();
                        if (b < 0) break;
                        if (b == '\n')
                        {
                            if (lineLen > 0)
                            {
                                string line = Utf8NoBom.GetString(lineBuf, 0, lineLen).Trim();
                                lineLen = 0;
                                if (line.Length > 0) HandleInboundCommand(line);
                            }
                            continue;
                        }
                        if (b == '\r') continue;
                        if (lineLen < MaxInboundLineBytes) lineBuf[lineLen++] = (byte)b;
                        else
                        {
                            lineLen = 0;
                            while (_running) { int d = stream.ReadByte(); if (d < 0 || d == '\n') break; }
                        }
                    }
                }
                catch { }
                finally
                {
                    _connected = false;
                    CloseActiveClient();
                }
                if (_running) Thread.Sleep(2000);
            }
        }

        private static void WriteLoop()
        {
            while (_running)
            {
                string line = null;
                lock (OutLock)
                {
                    while (_running && (!_connected || OutboundQueue.Count == 0)) Monitor.Wait(OutLock, 500);
                    if (!_running) break;
                    if (_connected && OutboundQueue.Count > 0) line = OutboundQueue.Dequeue();
                }
                if (string.IsNullOrEmpty(line)) continue;
                try
                {
                    NetworkStream s = _stream;
                    if (s != null)
                    {
                        byte[] bytes = Utf8NoBom.GetBytes(line + "\n");
                        s.Write(bytes, 0, bytes.Length);
                        s.Flush();
                    }
                }
                catch { _connected = false; CloseActiveClient(); }
            }
        }

        private static void SendHelloNow(NetworkStream stream)
        {
            StringBuilder sb = new StringBuilder(160);
            JsonWriter w = new JsonWriter(sb);
            w.WriteObjectStart();
            w.WritePropertyName("type"); w.Write("hello");
            w.WritePropertyName("account_id"); w.Write(ModConfig.AccountId);
            w.WritePropertyName("username"); w.Write(ModConfig.Username);
            w.WritePropertyName("role"); w.Write(ModConfig.Role);
            w.WritePropertyName("pid"); w.Write(_pid);
            w.WriteObjectEnd();
            byte[] bytes = Utf8NoBom.GetBytes(sb.ToString() + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private static void HandleInboundCommand(string jsonLine)
        {
            JsonData doc;
            try { doc = JsonMapper.ToObject(jsonLine); }
            catch { return; }
            if (doc == null || !doc.IsObject || !doc.ContainsKey("cmd")) return;

            string cmd = ReadString(doc, "cmd");
            if (cmd == "auth_init")
            {
                string pwd = ReadString(doc, "password");
                ModDispatchQueue.Enqueue(delegate { ModConfig.SetPassword(pwd); });
            }
            else if (cmd == "set_auto")
            {
                bool enabled = ReadBool(doc, "enabled", false);
                ModDispatchQueue.Enqueue(delegate { ModHooks.Automation.SetAutoEnabled(enabled, "ipc"); });
            }
            else if (cmd == "reset_stats")
            {
                ModDispatchQueue.Enqueue(delegate { ModHooks.Automation.ResetStats(); });
            }
            else if (cmd == "update_config")
            {
                int targetMap = ReadInt(doc, "target_map", ModConfig.TargetMapId);
                int targetZone = ReadInt(doc, "target_zone", ModConfig.TargetZoneId);
                int kepX = ReadInt(doc, "kep_x", ModConfig.KepX);
                int kepY = ReadInt(doc, "kep_y", ModConfig.KepY);
                string kepAntiAfk = ReadString(doc, "kep_anti_afk");
                bool kepAutoBean = ReadBool(doc, "kep_auto_bean", ModConfig.KepAutoEatBean);
                bool kepAskBean = ReadBool(doc, "kep_ask_bean", ModConfig.KepAutoAskClanBean);
                bool kepUseYardat = ReadBool(doc, "kep_use_yardat", ModConfig.KepUseYardat);
                bool kepFastFuture = ReadBool(doc, "kep_fast_future", ModConfig.KepFastFuture);
                string victimMode = ReadString(doc, "victim_mode");
                int victimX = ReadInt(doc, "victim_x", ModConfig.VictimX);
                int victimY = ReadInt(doc, "victim_y", ModConfig.VictimY);
                bool victimHugMob = ReadBool(doc, "victim_hug_mob", ModConfig.VictimHugMobIfIdle);
                bool victimUseYardat = ReadBool(doc, "victim_use_yardat", ModConfig.VictimUseYardat);
                bool victimPickGold = ReadBool(doc, "victim_pick_gold", ModConfig.VictimAutoPickGold);
                int victimFallbackSec = ReadInt(doc, "victim_fallback_sec", ModConfig.VictimFallbackHomeSec);
                long targetPower = ReadLong(doc, "target_power", ModConfig.TargetPower);
                bool fastFuture = ReadBool(doc, "fast_future", ModConfig.FastFutureShip);
                bool useCapsule = ReadBool(doc, "use_capsule", ModConfig.UseCapsule);
                bool autoCaptcha = ReadBool(doc, "auto_captcha", ModConfig.AutoCaptchaEnabled);
                bool bossDodge = ReadBool(doc, "boss_dodge", ModConfig.BossDodgeEnabled);
                bool blackScreen = ReadBool(doc, "black_screen", ModConfig.BlackScreen);
                bool reduceGfx = ReadBool(doc, "reduce_gfx", ModConfig.ReduceGfx);
                int mapDelay = ReadInt(doc, "map_delay", ModConfig.MapDelayMs);
                int fps = ReadInt(doc, "fps", ModConfig.TargetFps);
                float gameSpeed = ReadFloat(doc, "game_speed", ModConfig.GameSpeed);
                bool showHud = ReadBool(doc, "show_hud", ModConfig.ShowHud);
                bool privacyMode = ReadBool(doc, "privacy_mode", ModConfig.PrivacyMode);
                int winW = ReadInt(doc, "win_w", ModConfig.WindowWidth);
                int winH = ReadInt(doc, "win_h", ModConfig.WindowHeight);
                string role = ReadString(doc, "role");

                ModDispatchQueue.Enqueue(delegate
                {
                    ModConfig.ApplyRuntimeSettings(
                        targetMap, targetZone, kepX, kepY, kepAntiAfk, kepAutoBean, kepAskBean, kepUseYardat, kepFastFuture,
                        victimMode, victimX, victimY, victimHugMob, victimUseYardat, victimPickGold, victimFallbackSec, targetPower,
                        fastFuture, useCapsule, autoCaptcha, bossDodge, blackScreen, reduceGfx,
                        mapDelay, fps, gameSpeed, showHud, privacyMode, winW, winH, role);
                    ModHooks.Automation.OnConfigUpdated();
                });
            }
            else if (cmd == "sync_party")
            {
                int targetMapId = ReadInt(doc, "target_map_id", ModConfig.TargetMapId);
                int targetZoneId = ReadInt(doc, "target_zone_id", ModConfig.TargetZoneId);
                int anchorCharId = ReadInt(doc, "anchor_char_id", 0);
                string anchorUser = ReadString(doc, "anchor_username");
                string anchorName = ReadString(doc, "anchor_char_name");
                int anchorMapId = ReadInt(doc, "anchor_map_id", -1);
                int anchorZoneId = ReadInt(doc, "anchor_zone_id", -1);
                int[] kepIds = ReadIntArray(doc, "kep_char_ids");
                int readyKepCount = ReadInt(doc, "ready_kep_count", 0);
                int victimCharId = ReadInt(doc, "victim_char_id", 0);
                string victimUser = ReadString(doc, "victim_username");
                string victimName = ReadString(doc, "victim_char_name");
                bool victimDead = ReadBool(doc, "victim_dead", false);
                int victimX = ReadInt(doc, "victim_x", 0);
                int victimY = ReadInt(doc, "victim_y", 0);
                string reviveAssigneeId = ReadString(doc, "revive_assignee_id");
                int[] victimIds = ReadIntArray(doc, "victim_char_ids");
                string[] victimNames = ReadStringArray(doc, "victim_names");
                int[] allyIds = ReadIntArray(doc, "ally_char_ids");
                string[] allyNames = ReadStringArray(doc, "ally_names");

                ModDispatchQueue.Enqueue(delegate
                {
                    ModHooks.Automation.OnPartySync(
                        targetMapId, targetZoneId,
                        anchorCharId, anchorUser, anchorName, anchorMapId, anchorZoneId,
                        kepIds, readyKepCount,
                        victimCharId, victimUser, victimName, victimDead, victimX, victimY,
                        reviveAssigneeId, victimIds, victimNames, allyIds, allyNames);
                });
            }
            else if (cmd == "captcha_answer")
            {
                string reqId = ReadString(doc, "request_id");
                string ans = ReadString(doc, "answer");
                string err = ReadString(doc, "error");
                ModDispatchQueue.Enqueue(delegate { AutoCaptcha.OnAnswerFromManager(reqId, ans, err); });
            }
            else if (cmd == "go_map")
            {
                int mapId = ReadInt(doc, "map_id", 0);
                ModDispatchQueue.Enqueue(delegate { ModHooks.Automation.GoToMap(mapId); });
            }
            else if (cmd == "quit")
            {
                ModDispatchQueue.Enqueue(delegate { Main.exit(); });
            }
        }

        private static void EnqueueLine(string line)
        {
            lock (OutLock)
            {
                if (OutboundQueue.Count >= MaxOutboundQueue) OutboundQueue.Dequeue();
                OutboundQueue.Enqueue(line);
                Monitor.Pulse(OutLock);
            }
        }

        private static void CloseActiveClient()
        {
            NetworkStream s = _stream; _stream = null;
            TcpClient c = _client; _client = null;
            if (s != null) { try { s.Close(); } catch { } }
            if (c != null) { try { c.Close(); } catch { } }
        }

        private static string ReadString(JsonData doc, string key)
        {
            if (!doc.ContainsKey(key) || doc[key] == null) return string.Empty;
            return doc[key].ToString();
        }

        private static bool ReadBool(JsonData doc, string key, bool fallback)
        {
            if (!doc.ContainsKey(key) || doc[key] == null) return fallback;
            JsonData val = doc[key];
            if (val.IsBoolean) return (bool)val;
            string s = val.ToString().Trim();
            if (s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static int ReadInt(JsonData doc, string key, int fallback)
        {
            if (!doc.ContainsKey(key) || doc[key] == null) return fallback;
            JsonData val = doc[key];
            if (val.IsInt) return (int)val;
            if (val.IsLong) return (int)(long)val;
            int parsed;
            return int.TryParse(val.ToString(), out parsed) ? parsed : fallback;
        }

        private static long ReadLong(JsonData doc, string key, long fallback)
        {
            if (!doc.ContainsKey(key) || doc[key] == null) return fallback;
            JsonData val = doc[key];
            if (val.IsLong) return (long)val;
            if (val.IsInt) return (int)val;
            long parsed;
            return long.TryParse(val.ToString(), out parsed) ? parsed : fallback;
        }

        private static float ReadFloat(JsonData doc, string key, float fallback)
        {
            if (!doc.ContainsKey(key) || doc[key] == null) return fallback;
            JsonData val = doc[key];
            if (val.IsDouble) return (float)(double)val;
            if (val.IsInt) return (int)val;
            float parsed;
            return float.TryParse(val.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : fallback;
        }

        private static int[] ReadIntArray(JsonData doc, string key)
        {
            if (!doc.ContainsKey(key) || doc[key] == null || !doc[key].IsArray) return new int[0];
            JsonData arr = doc[key];
            int[] res = new int[arr.Count];
            for (int i = 0; i < arr.Count; i++)
            {
                int v;
                res[i] = (arr[i] != null && int.TryParse(arr[i].ToString(), out v)) ? v : 0;
            }
            return res;
        }

        private static string[] ReadStringArray(JsonData doc, string key)
        {
            if (!doc.ContainsKey(key) || doc[key] == null || !doc[key].IsArray) return new string[0];
            JsonData arr = doc[key];
            string[] res = new string[arr.Count];
            for (int i = 0; i < arr.Count; i++) res[i] = arr[i] != null ? arr[i].ToString() : string.Empty;
            return res;
        }
    }
}
