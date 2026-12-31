using System.Diagnostics;
using System.Runtime.InteropServices;
using Itachi.Core;
using Itachi.Hands;

namespace Itachi.Service;

/// <summary>
/// Releases any modifier or escape keys that might have stayed pressed when an emergency stop fires
/// (Ctrl+Alt+End, double-Esc, or voice "stop"). Uses only built-in Win32 user32 APIs.
/// </summary>
public static class KeySafety
{
    [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);
    const uint KEYEVENTF_KEYUP = 0x0002;
    static readonly byte[] ModifierVks =
    [
        0x11, 0xA2, 0xA3, // Ctrl, LCtrl, RCtrl
        0x10, 0xA0, 0xA1, // Shift, LShift, RShift
        0x12, 0xA4, 0xA5, // Alt, LAlt, RAlt
        0x5B, 0x5C,       // LWin, RWin
        0x1B              // Esc
    ];

    public static int ReleaseCount { get; private set; }

    public static int ReleaseHeldKeys()
    {
        foreach (var vk in ModifierVks)
            try { keybd_event(vk, 0, KEYEVENTF_KEYUP, 0); } catch { }
        ReleaseCount++;
        Log.Info($"safety: released {ModifierVks.Length} modifier/esc keys (total releases={ReleaseCount})");
        return ModifierVks.Length;
    }
}

/// <summary>
/// Global human-input pause guard. Monitors Win32 GetLastInputInfo across ALL multi-step GUI/tool executions
/// and pauses the running automation if the user physically moves the mouse or presses a key—while ignoring
/// ITACHI's own synthetic inputs via a short grace window around MarkSynthetic().
/// </summary>
public sealed class HumanGuard(Kernel k)
{
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint Size; public uint Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);

    readonly Lock _gate = new();
    int _depth;
    uint _baselineTick;
    long _lastSyntheticMs;
    (int X, int Y)? _lastCursor;
    bool _paused;
    string _reason = "";
    int _pauseCount;
    DateTimeOffset? _lastPausedAt;

    public bool Active { get { lock (_gate) return _depth > 0; } }
    public bool Paused { get { lock (_gate) return _paused; } }
    public string Reason { get { lock (_gate) return _reason; } }
    public int PauseCount { get { lock (_gate) return _pauseCount; } }

    static uint CurrentInputTick()
    {
        var info = new LASTINPUTINFO { Size = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? info.Time : 0;
    }

    static (int X, int Y)? Cursor() => GetCursorPos(out var p) ? (p.X, p.Y) : null;

    public void Reset()
    {
        lock (_gate)
        {
            _paused = false;
            _reason = "";
        }
    }

    /// <summary>Call right before/after ITACHI dispatches synthetic input so it never self-pauses.</summary>
    public void MarkSynthetic()
    {
        lock (_gate)
        {
            _lastSyntheticMs = Environment.TickCount64;
            _baselineTick = CurrentInputTick();
            _lastCursor = Cursor();
        }
    }

    /// <summary>Begins tracking a GUI/multi-step run so real human input pauses it automatically.</summary>
    public IDisposable BeginRun()
    {
        lock (_gate)
        {
            if (_depth == 0)
            {
                _paused = false;
                _reason = "";
                _baselineTick = CurrentInputTick();
                _lastCursor = Cursor();
            }
            _depth++;
        }
        return new Scope(this);
    }

    /// <summary>Returns true and triggers pause if real human mouse/keyboard input occurred outside ITACHI's grace window.</summary>
    public bool CheckHumanInterrupt()
    {
        bool shouldPause = false;
        string why = "";
        lock (_gate)
        {
            if (_depth <= 0 || _paused) return _paused;
            // Grace window after ITACHI's own synthetic input so it never fights or pauses itself.
            if (Environment.TickCount64 - _lastSyntheticMs < 400) return false;

            var tick = CurrentInputTick();
            var cur = Cursor();
            bool tickMoved = tick != 0 && _baselineTick != 0 && tick != _baselineTick;
            bool cursorMoved = cur is { } c && _lastCursor is { } p && (Math.Abs(c.X - p.X) + Math.Abs(c.Y - p.Y) >= 24);
            if (tickMoved || cursorMoved)
            {
                shouldPause = true;
                why = cursorMoved ? "human mouse movement detected" : "human keyboard/mouse input detected";
                _paused = true;
                _reason = why;
                _pauseCount++;
                _lastPausedAt = k.Clock.Now;
            }
        }

        if (shouldPause)
        {
            Log.Info($"safety: auto-paused run ({why})");
            k.Events.Publish("safety.paused", new { reason = why });
            k.Pipe.Broadcast("safety.pause", new { reason = why });
            k.Assistant.Interrupt();
        }
        return shouldPause;
    }

    public object Status()
    {
        lock (_gate)
            return new
            {
                active = _depth > 0,
                paused = _paused,
                reason = _reason,
                pauseCount = _pauseCount,
                lastPausedAt = _lastPausedAt
            };
    }

    sealed class Scope(HumanGuard g) : IDisposable
    {
        int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (g._gate)
                if (g._depth > 0) g._depth--;
        }
    }
}

/// <summary>
/// Optional lightweight change-gated screenshot watcher for canvas/non-accessible apps where UI Automation cannot
/// see controls. Captures a tiny 64x36 grayscale frame and only fires when the visual diff exceeds threshold.
/// Suspends completely (0 captures, 0 FPS, 0% GPU) whenever Game Mode is ON.
/// </summary>
public sealed class VisualWatcher(Kernel k)
{
    [DllImport("user32.dll")] static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint hdc, nint h);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(nint hdcDest, int xDest, int yDest, int wDest, int hDest, nint hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
    [DllImport("gdi32.dll")] static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint ho);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint hdc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int nIndex);
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public uint Size; public int W, H; public ushort Planes, Bits; public uint Comp, Image; public int Xp, Yp; public uint Used, Important; }

    const int ThumbW = 64, ThumbH = 36;
    readonly Lock _gate = new();
    byte[]? _prev;
    bool _enabled;
    int _captures, _changes;
    double _lastDiffPct;
    DateTimeOffset? _lastChangeAt;

    public bool Enabled { get { lock (_gate) return _enabled || k.Settings.Flag("visual_watch.enabled", false); } }
    public double Threshold => Math.Clamp(k.Settings.Number("visual_watch.threshold", 2.5), 0.2, 50.0);

    public void SetEnabled(bool on)
    {
        lock (_gate)
        {
            _enabled = on;
            if (!on) _prev = null;
        }
        k.Settings.Set("visual_watch.enabled", on ? "true" : "false", Origin.Owner);
        Log.Info($"visual watch {(on ? "ON" : "OFF")}");
    }

    public bool Poll()
    {
        // Hard suspension during Game Mode: zero screen capture, zero CPU/GPU overhead.
        if (!Enabled || k.GameMode.Active || k.Guardian.Halted) return false;

        var frame = CaptureGrayscaleThumb();
        if (frame == null) return false;

        bool changed = false;
        double diffPct = 0;
        lock (_gate)
        {
            _captures++;
            if (_prev == null || _prev.Length != frame.Length)
            {
                _prev = frame;
                _lastDiffPct = 0;
                return false;
            }
            long sum = 0;
            for (int i = 0; i < frame.Length; i++) sum += Math.Abs(frame[i] - _prev[i]);
            diffPct = (sum / (frame.Length * 255.0)) * 100.0;
            _lastDiffPct = Math.Round(diffPct, 2);
            if (diffPct >= Threshold)
            {
                _prev = frame;
                _changes++;
                _lastChangeAt = k.Clock.Now;
                changed = true;
            }
        }

        if (changed)
        {
            k.Events.Publish("visual.changed", new { diffPct = Math.Round(diffPct, 2), threshold = Threshold });
            k.Pipe.Broadcast("visual.changed", new { diffPct = Math.Round(diffPct, 2) });
        }
        return changed;
    }

    static byte[]? CaptureGrayscaleThumb()
    {
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        if (sw <= 0 || sh <= 0) return null;
        nint sc = 0, dc = 0, bmp = 0, old = 0;
        try
        {
            sc = GetDC(0); if (sc == 0) return null;
            dc = CreateCompatibleDC(sc); if (dc == 0) return null;
            bmp = CreateCompatibleBitmap(sc, ThumbW, ThumbH); if (bmp == 0) return null;
            old = SelectObject(dc, bmp);
            StretchBlt(dc, 0, 0, ThumbW, ThumbH, sc, 0, 0, sw, sh, 0x00CC0020);
            SelectObject(dc, old); old = 0;
            var bi = new BITMAPINFOHEADER { Size = 40, W = ThumbW, H = -ThumbH, Planes = 1, Bits = 32 };
            var bgra = new byte[ThumbW * ThumbH * 4];
            if (GetDIBits(sc, bmp, 0, ThumbH, bgra, ref bi, 0) == 0) return null;
            var gray = new byte[ThumbW * ThumbH];
            for (int i = 0, j = 0; i < gray.Length; i++, j += 4)
                gray[i] = (byte)((bgra[j + 2] * 77 + bgra[j + 1] * 150 + bgra[j] * 29) >> 8);
            return gray;
        }
        catch { return null; }
        finally
        {
            if (old != 0 && dc != 0) SelectObject(dc, old);
            if (bmp != 0) DeleteObject(bmp);
            if (dc != 0) DeleteDC(dc);
            if (sc != 0) _ = ReleaseDC(0, sc);
        }
    }

    public object Status()
    {
        lock (_gate)
            return new
            {
                enabled = _enabled || k.Settings.Flag("visual_watch.enabled", false),
                suspendedByGameMode = k.GameMode.Active,
                threshold = Threshold,
                captures = _captures,
                changes = _changes,
                lastDiffPct = _lastDiffPct,
                lastChangeAt = _lastChangeAt
            };
    }
}
