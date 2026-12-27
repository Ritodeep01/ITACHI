using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace Itachi.Hands;

public sealed record PlaybackSnapshot(bool Playing, string Title, string Artist, string Source, float Peak);
public sealed record VerifyResult(bool Ok, string Reason, bool TitleMatched, string NowPlaying, float Peak);

/// <summary>
/// Universal closed-loop action verification across desktop apps, Electron apps, and browsers.
/// Uses Windows GSMTC sessions + WASAPI peak audio meter (IAudioMeterInformation),
/// Win32 IsZoomed, and Win32 clipboard text reads. Never fakes success.
/// </summary>
public static class Verify
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { int EnumAudioEndpoints(int flow, int mask, out nint all); int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { int Activate(ref Guid id, int ctx, nint p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation { int GetPeakValue(out float peak); }

    [DllImport("user32.dll")] public static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint h);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint fmt);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);

    /// <summary>Live WASAPI peak output meter on the default speakers (0.0 to 1.0).</summary>
    public static float AudioPeak()
    {
        if (!HandsService.InputArmed) return 0f;
        try
        {
            var e = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (e.GetDefaultAudioEndpoint(0, 1, out var d) != 0) return 0f;
            var id = typeof(IAudioMeterInformation).GUID;
            if (d.Activate(ref id, 23, 0, out var o) != 0) { Marshal.ReleaseComObject(d); Marshal.ReleaseComObject(e); return 0f; }
            try { ((IAudioMeterInformation)o).GetPeakValue(out var peak); return peak; }
            finally { Marshal.ReleaseComObject(o); Marshal.ReleaseComObject(d); Marshal.ReleaseComObject(e); }
        }
        catch { return 0f; }
    }

    /// <summary>Reads ALL Windows media sessions (preferring an actively playing session matching sourceHint, if provided).</summary>
    public static async Task<PlaybackSnapshot> MediaState(string? sourceHint = null)
    {
        var peak = AudioPeak();
        if (!HandsService.InputArmed) return new(false, "", "", "", peak);
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = mgr.GetSessions();
            PlaybackSnapshot? best = null;
            foreach (var s in sessions)
            {
                var status = s.GetPlaybackInfo().PlaybackStatus;
                var playing = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                string title = "", artist = "";
                try
                {
                    var p = await s.TryGetMediaPropertiesAsync();
                    title = p.Title ?? "";
                    artist = p.Artist ?? "";
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
                var src = s.SourceAppUserModelId ?? "";
                var snap = new PlaybackSnapshot(playing, title, artist, src, peak);
                var matchesHint = !string.IsNullOrWhiteSpace(sourceHint) && src.Contains(sourceHint, StringComparison.OrdinalIgnoreCase);
                if (playing && matchesHint) return snap;
                if (best == null || (playing && !best.Playing) || (!best.Playing && matchesHint))
                    best = snap;
            }
            return best ?? new(false, "", "", "", peak);
        }
        catch { return new(false, "", "", "", peak); }
    }

    public static bool MatchesQuery(string query, string title, string artist)
    {
        var words = query.ToLowerInvariant()
            .Split([' ', '-', '_', ',', '.', '|', '/', ':'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2 && w is not ("play" or "song" or "songs" or "hit" or "hits" or "all" or "music" or "video" or "on" or "in" or "the" or "and"))
            .ToArray();
        if (words.Length == 0) return !string.IsNullOrWhiteSpace(title);
        var hay = $"{title} {artist}".ToLowerInvariant();
        return words.Any(w => hay.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>
    /// Polls GSMTC playback state AND WASAPI peak audio meter until playback is genuinely confirmed
    /// (never trusts mere action dispatch).
    /// </summary>
    public static async Task<VerifyResult> Playback(string query, string? beforeTitle, string? sourceHint, TimeSpan wait, CancellationToken c)
    {
        PlaybackSnapshot last = new(false, "", "", "", 0f);
        for (var sw = Stopwatch.StartNew(); sw.Elapsed < wait;)
        {
            c.ThrowIfCancellationRequested();
            last = await MediaState(sourceHint);
            var label = string.IsNullOrWhiteSpace(last.Artist) ? last.Title : $"{last.Title} — {last.Artist}";
            var matched = MatchesQuery(query, last.Title, last.Artist);
            var changed = !string.IsNullOrWhiteSpace(last.Title) && !string.Equals(last.Title, beforeTitle, StringComparison.OrdinalIgnoreCase);
            var audible = last.Peak > 0.002f;

            if (last.Playing && (changed || matched || audible))
                return new(true, "Verified playing.", matched, label, last.Peak);

            // Some players emit audio before updating GSMTC Playing state.
            if (audible && (changed || matched))
                return new(true, "Verified audio output.", matched, label, last.Peak);

            await Task.Delay(250, c);
        }
        var lastLabel = string.IsNullOrWhiteSpace(last.Artist) ? last.Title : $"{last.Title} — {last.Artist}";
        return new(false, last.Playing ? "Media session is playing a different track." : "Playback has not started yet.", false, lastLabel, last.Peak);
    }

    /// <summary>Reads current Unicode text on the Windows clipboard without touching it.</summary>
    public static string? ClipboardText()
    {
        if (!HandsService.InputArmed) return null;
        try
        {
            if (!OpenClipboard(0)) return null;
            try
            {
                var h = GetClipboardData(13 /* CF_UNICODETEXT */);
                if (h == 0) return null;
                var p = GlobalLock(h);
                if (p == 0) return null;
                try { return Marshal.PtrToStringUni(p); }
                finally { GlobalUnlock(h); }
            }
            finally { CloseClipboard(); }
        }
        catch { return null; }
    }
}
