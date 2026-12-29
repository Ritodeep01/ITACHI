using System.Diagnostics;
using System.Runtime.InteropServices;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Hands;

namespace Itachi.Service;

/// <summary>
/// Automatic low-power Game Mode (Standby). When a fullscreen DirectX game or a configured game executable is in the
/// foreground (or when toggled manually), ITACHI suspends overlays/animations, pauses background polling and lowers
/// process priority so games keep full CPU/GPU performance. Only lightweight wake-word detection and basic media/volume
/// controls remain ready.
/// </summary>
public sealed class GameMode(Kernel k)
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Rect r);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    static readonly HashSet<string> DefaultGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "VALORANT-Win64-Shipping", "valorant", "cs2", "csgo", "dota2", "FortniteClient-Win64-Shipping",
        "GTA5", "GTAV", "Overwatch", "League of Legends", "LeagueClientUx", "eldenring", "Cyberpunk2077",
        "Minecraft", "javaw", "RocketLeague", "r5apex", "TslGame", "PUBG", "BlackOpsColdWar",
        "ModernWarfare", "cod", "bg3", "bg3_dx11", "witcher3", "rdr2", "Starfield", "HollowKnight",
        "Hades", "Hades2", "Apex", "RainbowSix", "destiny2", "GenshinImpact", "ZenlessZoneZero",
        "HonkaiStarRail", "Warframe", "ForzaHorizon5", "FIFA23", "FC24", "FC25", "tekken8"
    };

    static readonly HashSet<string> ExcludedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "chrome", "msedge", "firefox", "opera", "vivaldi", "arc", "zen",
        "explorer", "code", "devenv", "windowsterminal", "powershell", "pwsh", "cmd",
        "notepad", "winword", "excel", "powerpnt", "onenote", "teams", "spotify", "vlc",
        "dwm", "searchhost", "shellexperiencehost", "applicationframehost", "taskmgr",
        "itachicore", "itachispatial", "itachisettings"
    };

    readonly Lock _gate = new();
    bool _active, _manual;
    string _reason = "";
    DateTimeOffset? _since;
    int _transitions;
    double _lastTransitionMs;

    public bool Active { get { lock (_gate) return _active; } }
    public bool Manual { get { lock (_gate) return _manual; } }
    public string Reason { get { lock (_gate) return _reason; } }
    public int TransitionCount { get { lock (_gate) return _transitions; } }
    public double LastTransitionMs { get { lock (_gate) return _lastTransitionMs; } }

    public HashSet<string> ConfiguredProcesses()
    {
        var set = new HashSet<string>(DefaultGames, StringComparer.OrdinalIgnoreCase);
        var extra = k.Settings.Get("game_mode.processes", "");
        if (!string.IsNullOrWhiteSpace(extra))
            foreach (var raw in extra.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                set.Add(NormalizeName(raw));
        return set;
    }

    static string NormalizeName(string s)
    {
        s = s.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s;
    }

    /// <summary>Checks whether a fullscreen DirectX game or configured game process currently owns the foreground.</summary>
    public (bool On, string Reason) Detect()
    {
        if (!k.Settings.Flag("auto_game_mode", true)) return (false, "");
        Win32Window? f;
        try { f = Desk.Front(); } catch { return (false, ""); }
        if (f == null || Desk.Own.Contains(f.Pid)) return (false, "");

        var app = NormalizeName(f.App);
        if (string.IsNullOrWhiteSpace(app)) return (false, "");

        if (SHQueryUserNotificationState(out var state) == 0 && state == 3)
            return (true, $"fullscreen DirectX app ({f.App})");

        if (ConfiguredProcesses().Contains(app))
            return (true, $"game process ({f.App})");

        if (!ExcludedApps.Contains(app) && IsFullscreenRect(f.Handle))
            return (true, $"fullscreen app ({f.App})");

        return (false, "");
    }

    static bool IsFullscreenRect(nint hwnd)
    {
        if (hwnd == 0 || !GetWindowRect(hwnd, out var r)) return false;
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        if (sw <= 0 || sh <= 0) return false;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        return r.Left <= 2 && r.Top <= 2 && w >= sw - 4 && h >= sh - 4;
    }

    /// <summary>Lightweight periodic check (safe to run every 1–2s with zero OCR/UIA overhead).</summary>
    public void Poll()
    {
        bool manual;
        lock (_gate) manual = _manual;
        if (manual) return;

        var (on, reason) = Detect();
        if (on != Active)
            Set(on, on ? reason : "game exited or lost focus", manual: false);
    }

    /// <summary>Transitions cleanly between Normal Mode and Game Mode without touching Sharingan or TTS state.</summary>
    public bool Set(bool on, string reason = "manual", bool manual = false)
    {
        var sw = Stopwatch.StartNew();
        bool changed;
        lock (_gate)
        {
            changed = _active != on;
            _active = on;
            _manual = on && manual;
            _reason = on ? reason : "";
            _since = on ? k.Clock.Now : null;
            if (changed) _transitions++;
        }

        try
        {
            Process.GetCurrentProcess().PriorityClass = on ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
        }
        catch (Exception e) { Log.Error("gamemode priority", e); }

        if (changed)
        {
            k.Local.Suspend(on ? $"game mode: {reason}" : null);
            k.Pipe.Broadcast("gamemode", new { on, reason, manual });
            k.Events.Publish("gamemode.changed", new { on, reason, manual });
            Log.Info($"game mode {(on ? "ON" : "OFF")} ({reason}, manual={manual})");
        }

        sw.Stop();
        lock (_gate) _lastTransitionMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
        return changed;
    }

    public object Status()
    {
        string priority;
        try { priority = Process.GetCurrentProcess().PriorityClass.ToString(); } catch { priority = "Unknown"; }
        lock (_gate)
            return new
            {
                active = _active,
                manual = _manual,
                autoEnabled = k.Settings.Flag("auto_game_mode", true),
                reason = _reason,
                priority,
                transitionCount = _transitions,
                lastTransitionMs = _lastTransitionMs,
                since = _since
            };
    }
}
