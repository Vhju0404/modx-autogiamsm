using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Mod.PowerDrop;

public sealed class BridgeCommand
{
    public string Cmd = "";
    public string RawJson = "";
}

public struct PowerDropTelemetry
{
    public string Role;
    public int CharId;
    public string CharName;
    public int PosX;
    public int PosY;
    public bool InGame;
    public bool IsDead;
    public bool HealReady;
    public int HealCdMs;
    public bool AutoEnabled;
    public string State;
    public string StatusCode;
    public string Status;
    public int MapId;
    public string MapName;
    public int ZoneId;
    public int OtherPlayers;
    public int CFlag;
    public long HP;
    public long HPMax;
    public long MP;
    public long MPMax;
    public long Damage;
    public int Defense;
    public int Crit;
    public long Potential;
    public bool HasYardat;
    public bool WearingYardat;
    public bool WearingInvisible;
    public bool SpotReady;
    public bool PetDead;
    public long PetHP;
    public long PetPower;
    public double GameSpeed;
    public long CurrentPower;
    public long InitialPower;
    public long ReducedPower;
    public long LastDrop;
    public int DeathCount;
    public long DropPerMin;
    public long TargetPower;
}

public sealed class PowerDropBridge
{
    private readonly string _accountId;
    private readonly string _username;
    private readonly int _port;
    private readonly int _pid;

    private readonly object _sendLock = new();
    private readonly Queue<string> _outbox = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly ConcurrentQueue<BridgeCommand> _inbox = new();

    private volatile bool _started;
    private volatile bool _stopping;
    private volatile bool _connected;
    private TcpClient _client;
    private StreamWriter _writer;
    private string _role = "victim";

    public bool IsConnected => _connected;

    public PowerDropBridge(string accountId, string username, string role, int port)
    {
        _accountId = accountId ?? "";
        _username = username ?? "";
        _role = PowerDropConfig.NormalizeRole(role);
        _port = port > 0 ? port : 20311;
        try { _pid = Process.GetCurrentProcess().Id; } catch { _pid = 0; }
    }

    public void Start()
    {
        if (_started || string.IsNullOrEmpty(_accountId)) return;
        _started = true;
        _stopping = false;
        new Thread(ReadLoop) { IsBackground = true, Name = "MX_PD_Read" }.Start();
        new Thread(WriteLoop) { IsBackground = true, Name = "MX_PD_Write" }.Start();
    }

    public void Stop()
    {
        _stopping = true;
        _started = false;
        lock (_sendLock)
        {
            _connected = false;
            _outbox.Clear();
            try { _writer?.Dispose(); } catch { }
            try { _client?.Close(); } catch { }
            _writer = null;
            _client = null;
        }
        try { _signal.Set(); } catch { }
    }

    public bool TryDequeue(out BridgeCommand cmd) => _inbox.TryDequeue(out cmd);

    public void SendLog(string level, string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "log");
            w.WriteString("account_id", _accountId);
            w.WriteString("username", _username);
            w.WriteString("level", string.IsNullOrEmpty(level) ? "INFO" : level);
            w.WriteString("message", message);
            w.WriteEndObject();
        }
        Enqueue(Encoding.UTF8.GetString(ms.ToArray()));
    }

    public void SendServerMaint(string message)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "server_maint");
            w.WriteString("account_id", _accountId);
            w.WriteString("username", _username);
            w.WriteString("message", message ?? "");
            w.WriteEndObject();
        }
        Enqueue(Encoding.UTF8.GetString(ms.ToArray()));
    }

    public void SendCaptcha(string reqId, string imgB64, string hint)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "captcha_solve");
            w.WriteString("account_id", _accountId);
            w.WriteString("username", _username);
            w.WriteString("request_id", reqId ?? "");
            w.WriteString("image_b64", imgB64 ?? "");
            w.WriteString("hint", hint ?? "");
            w.WriteEndObject();
        }
        Enqueue(Encoding.UTF8.GetString(ms.ToArray()));
    }

    public void SendTelemetry(PowerDropTelemetry t)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "telemetry");
            w.WriteString("account_id", _accountId);
            w.WriteString("username", _username);
            w.WriteString("role", t.Role ?? _role);
            w.WriteNumber("char_id", t.CharId);
            w.WriteString("char_name", t.CharName ?? "");
            w.WriteNumber("pos_x", t.PosX);
            w.WriteNumber("pos_y", t.PosY);
            w.WriteNumber("pid", _pid);
            w.WriteBoolean("in_game", t.InGame);
            w.WriteBoolean("is_dead", t.IsDead);
            w.WriteBoolean("heal_ready", t.HealReady);
            w.WriteNumber("heal_cd_ms", t.HealCdMs);
            w.WriteBoolean("auto_enabled", t.AutoEnabled);
            w.WriteString("state", t.State ?? "");
            w.WriteString("status_code", t.StatusCode ?? "");
            w.WriteString("status", t.Status ?? "");
            w.WriteNumber("map_id", t.MapId);
            w.WriteString("map_name", t.MapName ?? "");
            w.WriteNumber("zone_id", t.ZoneId);
            w.WriteNumber("other_players", t.OtherPlayers);
            w.WriteNumber("c_flag", t.CFlag);
            w.WriteNumber("hp", t.HP);
            w.WriteNumber("hp_max", t.HPMax);
            w.WriteNumber("mp", t.MP);
            w.WriteNumber("mp_max", t.MPMax);
            w.WriteNumber("damage", t.Damage);
            w.WriteNumber("defense", t.Defense);
            w.WriteNumber("crit", t.Crit);
            w.WriteNumber("potential", t.Potential);
            w.WriteBoolean("has_yardat", t.HasYardat);
            w.WriteBoolean("wearing_yardat", t.WearingYardat);
            w.WriteBoolean("wearing_invisible", t.WearingInvisible);
            w.WriteBoolean("spot_ready", t.SpotReady);
            w.WriteBoolean("pet_dead", t.PetDead);
            w.WriteNumber("pet_hp", t.PetHP);
            w.WriteNumber("pet_power", t.PetPower);
            w.WriteNumber("game_speed", t.GameSpeed);
            w.WriteNumber("current_power", t.CurrentPower);
            w.WriteNumber("initial_power", t.InitialPower);
            w.WriteNumber("reduced_power", t.ReducedPower);
            w.WriteNumber("last_drop", t.LastDrop);
            w.WriteNumber("death_count", t.DeathCount);
            w.WriteNumber("drop_per_min", t.DropPerMin);
            w.WriteNumber("target_power", t.TargetPower);
            w.WriteEndObject();
        }
        Enqueue(Encoding.UTF8.GetString(ms.ToArray()));
    }

    private string BuildHello()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "hello");
            w.WriteString("account_id", _accountId);
            w.WriteString("username", _username);
            w.WriteString("role", _role);
            w.WriteNumber("pid", _pid);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private void Enqueue(string line)
    {
        if (!_connected || string.IsNullOrEmpty(line)) return;
        lock (_sendLock)
        {
            if (_outbox.Count >= 64) _outbox.Dequeue();
            _outbox.Enqueue(line);
        }
        try { _signal.Set(); } catch { }
    }

    private void ReadLoop()
    {
        while (!_stopping)
        {
            TcpClient cli = null;
            StreamReader rd = null;
            StreamWriter wr = null;
            try
            {
                cli = new TcpClient { NoDelay = true };
                cli.Connect("127.0.0.1", _port);
                var stream = cli.GetStream();
                rd = new StreamReader(stream, Encoding.UTF8);
                wr = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

                string hello = BuildHello();
                lock (_sendLock)
                {
                    _client = cli;
                    _writer = wr;
                    _outbox.Clear();
                    _outbox.Enqueue(hello);
                    _connected = true;
                }
                _signal.Set();

                string line;
                while (!_stopping && (line = rd.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("cmd", out var c))
                        {
                            string cmdName = c.GetString() ?? "";
                            if (!string.IsNullOrEmpty(cmdName))
                                _inbox.Enqueue(new BridgeCommand { Cmd = cmdName, RawJson = line });
                        }
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                lock (_sendLock)
                {
                    _connected = false;
                    try { _writer?.Dispose(); } catch { }
                    try { _client?.Close(); } catch { }
                    _writer = null;
                    _client = null;
                }
                try { wr?.Dispose(); } catch { }
                try { rd?.Dispose(); } catch { }
                try { cli?.Close(); } catch { }
            }
            if (!_stopping) Thread.Sleep(2000);
        }
    }

    private void WriteLoop()
    {
        while (!_stopping)
        {
            _signal.WaitOne(500);
            if (_stopping) break;
            while (true)
            {
                string line = null;
                StreamWriter wr = null;
                lock (_sendLock)
                {
                    if (!_connected || _writer == null || _outbox.Count == 0) break;
                    line = _outbox.Dequeue();
                    wr = _writer;
                }
                if (line == null || wr == null) break;
                try { wr.WriteLine(line); }
                catch
                {
                    lock (_sendLock)
                    {
                        _connected = false;
                        try { _client?.Close(); } catch { }
                    }
                    break;
                }
            }
        }
    }
}
