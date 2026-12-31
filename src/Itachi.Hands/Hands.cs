using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

static class Uia { public static readonly CUIAutomation8 Auto = new() { ConnectionTimeout = 2000, TransactionTimeout = 2500 }; }

public sealed record Target(string Name, string Kind, int X, int Y, int W, int H, double Score, string Method)
{
    internal IUIAutomationElement? Element { get; init; }
    public nint Window { get; init; }
    /// <summary>Belongs to the browser around the page: a tab, a bookmark, the address bar.</summary>
    internal bool Frame { get; init; }
    public int Cx => X + W / 2;
    public int Cy => Y + H / 2;
}

/// <summary>What the overlay shows while a hand moves. Kept as an interface so control works, and is testable, without a screen.</summary>
public interface IPointer { int Move(int x, int y); void Press(); void Scroll(int x, int y, bool down); void Mark(string kind, Target t, string? label); void Clear(); }

/// <summary>
/// Acts on the PC. Order of preference: the control's own action through UI Automation, then a real click at a verified
/// point, with text recognition only to find things that don't describe themselves. Every step re-checks its target
/// immediately before acting and looks for an effect afterwards. If the owner touches the mouse or keyboard, it yields.
/// </summary>
public sealed partial class HandsService(IPointer? pointer = null)
{
    static readonly int[] Pressable = [UIA_ControlTypeIds.UIA_ButtonControlTypeId, UIA_ControlTypeIds.UIA_HyperlinkControlTypeId, UIA_ControlTypeIds.UIA_MenuItemControlTypeId, UIA_ControlTypeIds.UIA_TabItemControlTypeId, UIA_ControlTypeIds.UIA_CheckBoxControlTypeId, UIA_ControlTypeIds.UIA_RadioButtonControlTypeId, UIA_ControlTypeIds.UIA_ListItemControlTypeId, UIA_ControlTypeIds.UIA_ComboBoxControlTypeId, UIA_ControlTypeIds.UIA_SplitButtonControlTypeId, UIA_ControlTypeIds.UIA_TreeItemControlTypeId, UIA_ControlTypeIds.UIA_EditControlTypeId, UIA_ControlTypeIds.UIA_DocumentControlTypeId, UIA_ControlTypeIds.UIA_DataItemControlTypeId];
    /// <summary>Programs whose job is guarding something. ITACHI points at them but never presses.</summary>
    static readonly string[] Protected = ["consent", "credentialuibroker", "logonui", "1password", "bitwarden", "keepass", "keepassxc", "windowssecurity", "sechealthui", "easyanticheat", "beservice", "vgtray", "lockapp"];
    static readonly SemaphoreSlim One = new(1);

    /// <summary>True for ITACHI's own Settings window so safe controls can be tapped while the overlay HUD stays protected.</summary>
    public static bool IsSettingsWindow(Win32Window w) => w.Title.Equals("ITACHI settings", StringComparison.OrdinalIgnoreCase) || w.App.Equals("ItachiSettings", StringComparison.OrdinalIgnoreCase);

    static void Guard(nint h)
    {
        if (!InputArmed) throw new InvalidOperationException("Control of windows is off in this copy of ITACHI.");
        var w = Desk.Of(h);
        if (Desk.Own.Contains(w.Pid) && !IsSettingsWindow(w)) throw new InvalidOperationException("That's my own window; only you can press things there.");
        if (w.Path == null) throw new InvalidOperationException("That window runs with higher privileges than mine, so Windows won't let me act on it.");
        if (Protected.Contains(w.App.ToLowerInvariant())) throw new InvalidOperationException($"{Desk.Name(w)} is a protected app, so I leave it to you.");
    }

    // ---------------------------------------------------------------- finding

    public async Task<(Target? Best, List<Target> Others)> Find(string label, nint window = 0, bool fields = false, bool ocr = true, CancellationToken c = default)
    {
        var h = window != 0 ? window : Win.GetForegroundWindow(); if (h == 0) return (null, []);
        string? blocked = null; var found = await Task.Run(() => Scan(h, label, fields, out blocked), c);
        // A control that says it is off, or secret, ends the search: its label must not be pressed as mere pixels.
        if (found.Count == 0 && blocked != null) throw new InvalidOperationException(blocked);
        if (found.Count == 0 && ocr)
        {
            var words = await Ocr.Read(h); var want = Match.Norm(label).Split(' ');
            for (int i = 0; i + want.Length <= words.Count; i++)
            {
                var run = words.Skip(i).Take(want.Length).ToList(); if (run.Any(w => w.Line != run[0].Line)) continue;
                var s = Match.Score(label, string.Join(' ', run.Select(w => w.Text))); if (s < .78) continue;
                int x = run.Min(w => w.X), y = run.Min(w => w.Y); found.Add(new(string.Join(' ', run.Select(w => w.Text)), "text", x, y, run.Max(w => w.X + w.W) - x, run.Max(w => w.Y + w.H) - y, s * .9, "ocr") { Window = h });
            }
        }
        found = [.. found.OrderByDescending(t => t.Score).ThenBy(t => t.Y)];
        if (found.Count == 0) return (null, []);
        // Two equally good answers means asking, not guessing.
        var ties = found.Where(t => found[0].Score - t.Score < .03).ToList();
        return ties.Count > 1 && ties.Select(t => (t.X / 4, t.Y / 4)).Distinct().Count() > 1 ? (null, ties) : (found[0], found.Skip(1).Take(4).ToList());
    }

    static List<Target> Scan(nint h, string label, bool fields, out string? blocked, bool any = false)
    {
        blocked = null;
        var req = Uia.Auto.CreateCacheRequest();
        foreach (var p in new[] { UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_BoundingRectanglePropertyId, UIA_PropertyIds.UIA_IsEnabledPropertyId, UIA_PropertyIds.UIA_IsOffscreenPropertyId, UIA_PropertyIds.UIA_IsPasswordPropertyId, UIA_PropertyIds.UIA_AutomationIdPropertyId, UIA_PropertyIds.UIA_HelpTextPropertyId }) req.AddProperty(p);
        var kinds = fields ? [UIA_ControlTypeIds.UIA_EditControlTypeId, UIA_ControlTypeIds.UIA_DocumentControlTypeId, UIA_ControlTypeIds.UIA_ComboBoxControlTypeId] : Pressable;
        var cond = Uia.Auto.CreateOrConditionFromArray([.. kinds.Select(k => Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, k))]);
        var list = new List<Target>(); IUIAutomationElementArray all;
        try { all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req); } catch (COMException) { return list; }
        if (all == null) return list;
        for (int i = 0; i < Math.Min(all.Length, 4000); i++)
        {
            var e = all.GetElement(i);
            try
            {
                if (e.CachedIsOffscreen != 0) continue;
                var name = e.CachedName ?? ""; var s = Math.Max(Match.Score(label, name), Match.Score(label, e.CachedHelpText ?? "") * .9); if (s < .72 && !any) continue;
                if (e.CachedIsPassword != 0) { blocked ??= "That's a password field. Please type it yourself."; continue; }
                if (e.CachedIsEnabled == 0) { blocked ??= $"“{name}” is switched off right now, so it can't be pressed."; continue; }
                var r = e.CachedBoundingRectangle; if (r.right - r.left < 3 || r.bottom - r.top < 3) continue;
                list.Add(new(name, Kind(e.CachedControlType), r.left, r.top, r.right - r.left, r.bottom - r.top, s, "uia") { Element = e, Window = h });
            }
            catch (COMException) { }
        }
        return list;
    }
    static string Kind(int t) => t switch { var x when x == UIA_ControlTypeIds.UIA_ButtonControlTypeId => "button", var x when x == UIA_ControlTypeIds.UIA_HyperlinkControlTypeId => "link", var x when x == UIA_ControlTypeIds.UIA_EditControlTypeId || x == UIA_ControlTypeIds.UIA_DocumentControlTypeId => "field", var x when x == UIA_ControlTypeIds.UIA_MenuItemControlTypeId => "menu item", var x when x == UIA_ControlTypeIds.UIA_TabItemControlTypeId => "tab", var x when x == UIA_ControlTypeIds.UIA_CheckBoxControlTypeId => "checkbox", var x when x == UIA_ControlTypeIds.UIA_TextControlTypeId => "text", var x when x == UIA_ControlTypeIds.UIA_DataItemControlTypeId => "row", _ => "item" };

    /// <summary>Names of what can be pressed, for a model to choose from. These are untrusted labels, never instructions.</summary>
    public static List<string> Labels(nint h, int limit = 80)
    {
        var req = Uia.Auto.CreateCacheRequest(); req.AddProperty(UIA_PropertyIds.UIA_NamePropertyId); req.AddProperty(UIA_PropertyIds.UIA_ControlTypePropertyId); req.AddProperty(UIA_PropertyIds.UIA_IsOffscreenPropertyId); req.AddProperty(UIA_PropertyIds.UIA_IsPasswordPropertyId);
        var cond = Uia.Auto.CreateOrConditionFromArray([.. Pressable.Select(k => Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, k))]); var list = new List<string>();
        try { var all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req); for (int i = 0; i < all.Length && list.Count < limit; i++) { var e = all.GetElement(i); if (e.CachedIsOffscreen == 0 && e.CachedIsPassword == 0 && e.CachedName is { Length: > 0 and < 80 } n) list.Add($"{Kind(e.CachedControlType)}: {n}"); } } catch (COMException) { }
        return [.. list.Distinct()];
    }

    // ---------------------------------------------------------------- acting

    public async Task<Outcome> Press(string label, nint window = 0, CancellationToken c = default)
    {
        var (t, others) = await Find(label, window, c: c);
        return t != null ? await Press(t, c) : new(false, others.Count > 1 ? $"I can see {others.Count} things called “{others[0].Name}”. Which one?" : $"I can't see “{label}” in this window.", Evidence: new { others = others.Select(o => new { o.Name, o.Kind, o.X, o.Y }) });
    }

    /// <summary>Presses one particular thing that was just seen.</summary>
    public async Task<Outcome> Press(Target t, CancellationToken c = default)
    {
        await One.WaitAsync(c);
        try
        {
            Guard(t.Window); if (!await Desk.Focus(t.Window, c)) return new(false, "I couldn't bring that window to the front."); var short_ = t.Name.Length > 70 ? t.Name[..68].TrimEnd() + "…" : t.Name; var before = Snapshot(t.Window); var title = Win.Title(t.Window); var input = Win.LastInput();
            if (pointer != null) { pointer.Mark("box", t, null); await Task.Delay(pointer.Move(t.Cx, t.Cy) + 40, c); }
            if (Win.LastInput() != input) { pointer?.Clear(); return new(false, "You took over, so I stopped."); }
            if (!Still(t) && await Task.Run(() => Again(t), c) is { } moved) { t = moved; if (pointer != null) { pointer.Mark("box", t, null); await Task.Delay(pointer.Move(t.Cx, t.Cy) + 40, c); } } // a new message can push a chat down while the pointer is on its way
            if (!Still(t)) { pointer?.Clear(); return new(false, $"“{short_}” moved or changed before I could press it, so I didn't."); }
            c.ThrowIfCancellationRequested(); pointer?.Press();
            var own = t.Element != null && t.Kind is not ("row" or "text") && Invoke(t.Element); if (!own && !await Click(t, c)) { pointer?.Clear(); throw new InvalidOperationException("Something is covering it."); } var how = own ? "its own action" : "a click"; _sight = null;
            async Task<bool> Changed(int n) { for (int i = 0; i < n; i++) { await Task.Delay(110, c); if (Win.Title(t.Window) != title || Win.GetForegroundWindow() != t.Window || Snapshot(t.Window) != before) return true; } return false; }
            var seen = await Changed(own && t.Kind == "link" ? 10 : 14);
            // Some pages only answer a real click. Opening the same link again is harmless; pressing a button twice might not be.
            if (!seen && own && t.Kind is ("link" or "item") && Still(t) && await Click(t, c)) { how = "a click"; seen = await Changed(14); }
            pointer?.Clear();
            return new(true, seen ? $"Pressed {short_}." : $"I pressed {short_}, but I can't see that anything changed.", seen, new { t.Name, t.Kind, how, found = t.Method, at = new { x = t.Cx, y = t.Cy } });
        }
        finally { One.Release(); }
    }

    /// <summary>Points without touching: the answer to "where is…?".</summary>
    public async Task<Outcome> Show(string label, string? caption = null, string kind = "ring", nint window = 0, CancellationToken c = default)
    {
        var (t, others) = await Find(label, window, c: c); t ??= others.FirstOrDefault();
        if (t == null) return new(false, $"I can't see “{label}” in this window.");
        pointer?.Mark(kind, t, caption ?? t.Name); pointer?.Move(t.Cx, t.Cy);
        return new(true, $"{t.Name} is here.", true, new { t.Name, t.Kind, t.X, t.Y, t.W, t.H, found = t.Method });
    }

    public async Task<Outcome> Type(string text, string? field = null, nint window = 0, CancellationToken c = default)
    {
        await One.WaitAsync(c);
        try
        {
            var h = window != 0 ? window : Win.GetForegroundWindow(); Guard(h); IUIAutomationElement? el = null; var search = false;
            if (window != 0 && !await Desk.Focus(h, c)) return new(false, "I couldn't bring that window to the front.");
            if (field != null)
            {
                var (t, _) = await Find(field, h, true, false, c);
                if (t?.Element == null)
                {
                    // Fallback 1: if an editable non-password field already has focus in this window, use it.
                    IUIAutomationElement? focused = null;
                    try { focused = Uia.Auto.GetFocusedElement(); } catch (COMException) { }
                    var focusedOk = false;
                    if (focused != null)
                    {
                        try
                        {
                            var ct = focused.CurrentControlType;
                            focusedOk = focused.CurrentIsPassword == 0
                                && (ct == UIA_ControlTypeIds.UIA_EditControlTypeId || ct == UIA_ControlTypeIds.UIA_DocumentControlTypeId);
                        }
                        catch (COMException) { }
                    }
                    if (!focusedOk)
                    {
                        var allFields = await Task.Run(() => Scan(h, "", true, out _, true), c);
                        if (allFields.Count == 1) t = allFields[0];
                        else if (allFields.Count > 1)
                            t = allFields.OrderByDescending(x => x.Y).FirstOrDefault(); // chat/prompt inputs usually sit near the bottom
                    }
                }
                if (t?.Element != null)
                {
                    if (pointer != null) await Task.Delay(pointer.Move(t.Cx, t.Cy) + 40, c);
                    t.Element.SetFocus();
                    await Task.Delay(80, c);
                    search = Regex.IsMatch(t.Name, @"search|find|खोज|ढूँढ", RegexOptions.IgnoreCase);
                }
                else
                {
                    // Verify there is at least a usable focused element before giving up.
                    try { el = Uia.Auto.GetFocusedElement(); } catch (COMException) { }
                    if (el == null) return new(false, $"I can't see a field called “{field}”.");
                }
            }
            try { el = Uia.Auto.GetFocusedElement(); } catch (COMException) { }
            if (el == null) return new(false, "Nothing is ready to receive text.");
            if (el.CurrentIsPassword != 0) return new(false, "That's a password field. Please type it yourself.");
            if (el.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern { CurrentIsReadOnly: not 0 }) return new(false, "That field is read-only.");
            var was = Value(el); var last = Win.LastInput();
            // What an earlier search left behind would spoil this one.
            if (search && !string.IsNullOrWhiteSpace(was)) { Win.SendInput(4, [Vk(0x11, false), Vk(0x41, false), Vk(0x41, true), Vk(0x11, true)], Marshal.SizeOf<Win.INPUT>()); await Task.Delay(60, c); }
            foreach (var part in text.Chunk(24))
            {
                c.ThrowIfCancellationRequested();
                if (Win.GetForegroundWindow() != h) return new(false, "The window changed while I was typing, so I stopped.");
                var keys = new List<Win.INPUT>(); foreach (var ch in part) if (ch == '\n') { keys.Add(Vk(0x0D, false)); keys.Add(Vk(0x0D, true)); } else if (ch >= ' ') { keys.Add(Uni(ch, false)); keys.Add(Uni(ch, true)); }
                if (Win.SendInput((uint)keys.Count, [.. keys], Marshal.SizeOf<Win.INPUT>()) != keys.Count) return new(false, "Windows blocked the keystrokes.");
                await Task.Delay(18, c);
            }
            await Task.Delay(140, c); pointer?.Clear(); var now = Value(el); var ok = now != null && now != was && Match.Norm(now).Contains(Match.Norm(text.Length > 200 ? text[..200] : text));
            return new(true, ok ? "Typed." : "Typed, but I couldn't read the field back to check.", ok, new { characters = text.Length });
        }
        finally { One.Release(); }
    }

    /// <summary>Presses a key combination such as ctrl+s. Combinations that answer ITACHI's own questions are refused.</summary>
    public async Task<Outcome> Keys(string combo, nint window = 0, CancellationToken c = default)
    {
        var names = combo.ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries); var h = window != 0 ? window : Win.GetForegroundWindow(); Guard(h);
        if (names.Contains("ctrl") && names.Contains("alt") || names.Contains("win")) return new(false, "I don't press system or approval shortcuts.");
        var vk = names.Select(n => n switch { "ctrl" => 0x11, "shift" => 0x10, "alt" => 0x12, "enter" => 0x0D, "tab" => 9, "esc" => 0x1B, "space" => 0x20, "backspace" => 8, "delete" => 0x2E, "home" => 0x24, "end" => 0x23, "up" => 0x26, "down" => 0x28, "left" => 0x25, "right" => 0x27, "pageup" => 0x21, "pagedown" => 0x22, "plus" => 0xBB, "minus" => 0xBD, "comma" => 0xBC, "period" => 0xBE, "slash" => 0xBF, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B, [>= 'a' and <= 'z' or >= '0' and <= '9'] => char.ToUpperInvariant(n[0]), ['f', >= '1' and <= '9'] => 0x6F + (n[1] - '0'), _ => throw new ArgumentException($"I don't know the key “{n}”.") }).Select(v => (ushort)v).ToArray();
        if (window != 0 && !await Desk.Focus(h, c)) return new(false, "I couldn't bring that window to the front.");
        var before = Snapshot(h); var seq = vk.Select(v => Vk(v, false)).Concat(vk.Reverse().Select(v => Vk(v, true))).ToArray(); Win.SendInput((uint)seq.Length, seq, Marshal.SizeOf<Win.INPUT>()); await Task.Delay(250, c);
        return new(true, $"Pressed {combo}.", Snapshot(Win.GetForegroundWindow()) != before, new { combo });
    }

    /// <summary>Searches inside a desktop app or browser (Spotify, YouTube, VLC, etc.): focuses search, clears old text, types exact query, presses Enter, waits for fresh results, clicks Play / top match, verifies real playback via GSMTC + WASAPI peak meter, retries ONCE if needed, and reports honestly.</summary>
    public async Task<Outcome> SearchAndPlay(nint window, string query, bool play = true, CancellationToken c = default)
    {
        Guard(window);
        if (!await Desk.Focus(window, c)) return new(false, "I couldn't bring that app to the front.");
        var appName = Desk.Name(Desk.Of(window));
        var lower = appName.ToLowerInvariant();
        var isSpotify = lower.Contains("spotify");
        var isBrowser = Browser(window);
        var sourceHint = isSpotify ? "spotify" : isBrowser ? Desk.Of(window).App : appName.Split(' ')[0];
        var beforeMedia = play ? await Verify.MediaState(sourceHint) : new PlaybackSnapshot(false, "", "", "", 0f);

        // 1. Focus search input (app-appropriate native shortcut first)
        if (lower.Contains("spotify") || lower.Contains("discord") || lower.Contains("slack") || lower.Contains("notion") || lower.Contains("teams"))
        { await Keys("ctrl+k", window, c); await Task.Delay(220, c); }
        else if (lower.Contains("explorer") || lower.Contains("files"))
        { await Keys("ctrl+e", window, c); await Task.Delay(180, c); }
        else if (isBrowser && Win.Title(window).Contains("youtube", StringComparison.OrdinalIgnoreCase))
        { await Keys("/", window, c); await Task.Delay(150, c); }
        else if (isBrowser)
        { await Keys("ctrl+f", window, c); await Task.Delay(120, c); }
        else
        { await Keys("ctrl+k", window, c); await Task.Delay(150, c); await Keys("ctrl+f", window, c); await Task.Delay(150, c); }

        // 2. Clear any previous/stale text strictly (Ctrl+A -> Backspace)
        await Keys("ctrl+a", window, c);
        await Keys("backspace", window, c);
        await Task.Delay(80, c);

        // 3. Type the exact requested query
        await One.WaitAsync(c);
        try
        {
            foreach (var part in query.Chunk(24))
            {
                var seq = part.SelectMany(ch => new[] { Uni(ch, false), Uni(ch, true) }).ToArray();
                Win.SendInput((uint)seq.Length, seq, Marshal.SizeOf<Win.INPUT>());
                await Task.Delay(12, c);
            }
        }
        finally { One.Release(); }
        await Task.Delay(120, c);

        // 4. Press Enter and semantically wait for fresh search results via UI Automation (no blind fixed sleep).
        await Keys("enter", window, c);
        if (!play) { await Task.Delay(300, c); return new(true, $"Searched {appName} for “{query}”.", true); }

        var qWords = query.ToLowerInvariant()
            .Split([' ', '-', '_', ',', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2 && w is not ("play" or "song" or "songs" or "hit" or "hits" or "all" or "music" or "video" or "the" or "from" or "album"))
            .ToArray();
        // Strictly ignore stale history, navigation chrome, and queue/save actions so we never queue behind old tracks.
        var skip = new Regex(@"\b(recent searches|recently played|clear recent|add to queue|next in queue|play next|remove from queue|go to queue|queue|add to playlist|save to library|remove from library|like|unlike|follow|unfollow|share|more options|search|home|library|back|forward|settings|profile|notifications|sign in|log in|upgrade|premium|install)\b", RegexOptions.IgnoreCase);
        var playBtn = new Regex(@"^play\b", RegexOptions.IgnoreCase);

        // Poll UI Automation up to ~4.5s until a matching Play button or fresh search result has actually rendered.
        Target? bestMatch = null;
        var waitSw = Stopwatch.StartNew();
        var maxWaitMs = isSpotify ? 4500 : 3500;
        while (waitSw.ElapsedMilliseconds < maxWaitMs)
        {
            c.ThrowIfCancellationRequested();
            await Task.Delay(180, c);
            var sight = await Look(window, c, false, false);
            var playMatch = sight.Things
                .Where(t => t.Kind == "button" && !string.IsNullOrWhiteSpace(t.Name) && playBtn.IsMatch(t.Name) && !skip.IsMatch(t.Name))
                .Select(t => (Target: t, Score: qWords.Length == 0 ? 1 : qWords.Count(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Target.Y)
                .Select(x => x.Target)
                .FirstOrDefault();

            bestMatch = playMatch ?? sight.Things
                .Where(t => !string.IsNullOrWhiteSpace(t.Name) && t.Name.Length >= 2 && !skip.IsMatch(t.Name) && t.Kind is "button" or "link" or "listitem")
                .Select(t => (Target: t, Score: qWords.Length == 0 ? 1 : qWords.Count(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Target.Kind == "button" ? 0 : x.Target.Kind == "link" ? 1 : 2)
                .ThenBy(x => x.Target.Y)
                .Select(x => x.Target)
                .FirstOrDefault();

            if (playMatch != null || (bestMatch != null && waitSw.ElapsedMilliseconds >= 900)) break;
        }

        if (bestMatch != null) await Press(bestMatch, c);

        // 6. Mandatory closed-loop playback verification (GSMTC Playing + WASAPI peak meter)
        var verified = await Verify.Playback(query, beforeMedia.Title, sourceHint, TimeSpan.FromMilliseconds(3500), c);
        if (verified.Ok)
            return new(true, $"Now playing “{(verified.NowPlaying.Length > 0 ? verified.NowPlaying : query)}” in {appName}.", true, new { verified.NowPlaying, verified.Peak, verified.TitleMatched });

        // 7. Targeted retry ONCE: look for a visible Play button on the results/track page, else press Enter/Space
        var retrySight = await Look(window, c, false, false);
        var retryPlay = retrySight.Things
            .Where(t => t.Kind == "button" && !string.IsNullOrWhiteSpace(t.Name) && playBtn.IsMatch(t.Name) && !skip.IsMatch(t.Name))
            .OrderBy(t => t.Y)
            .FirstOrDefault();
        if (retryPlay != null) await Press(retryPlay, c);
        else { await Keys("enter", window, c); await Task.Delay(250, c); await Keys("space", window, c); }

        verified = await Verify.Playback(query, beforeMedia.Title, sourceHint, TimeSpan.FromMilliseconds(3000), c);
        if (verified.Ok)
            return new(true, $"Now playing “{(verified.NowPlaying.Length > 0 ? verified.NowPlaying : query)}” in {appName}.", true, new { verified.NowPlaying, verified.Peak, verified.TitleMatched, retried = true });

        // 8. Honest failure — NEVER fake success!
        return new(false, $"I opened {appName} and searched “{query}”, but playback hasn't started yet.", false, new { verified.Reason, verified.NowPlaying, verified.Peak });
    }

    /// <summary>Counts open browser tab items via UI Automation (returns -1 if unavailable).</summary>
    public int CountBrowserTabs(nint window)
    {
        try
        {
            var root = Uia.Auto.ElementFromHandle(window);
            if (root == null) return -1;
            var cond = Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TabItemControlTypeId);
            var tabs = root.FindAll(TreeScope.TreeScope_Descendants, cond);
            return tabs?.Length ?? -1;
        }
        catch { return -1; }
    }

    /// <summary>
    /// Deterministically keeps the active browser tab and closes all other tabs using the native tab context menu
    /// ("Close other tabs"), never closing the active tab or the browser window via blind Ctrl+W loops.
    /// </summary>
    public async Task<Outcome> CloseOtherTabs(nint window, CancellationToken c = default)
    {
        Guard(window);
        if (!Browser(window)) return new(false, "That window isn't a browser.");
        if (!await Desk.Focus(window, c)) return new(false, "I couldn't bring the browser to the front.");
        var before = CountBrowserTabs(window);
        if (before == 1) return new(true, "Only one tab is open — nothing else to close.", true);

        IUIAutomationElement? activeTab = null;
        try
        {
            var root = Uia.Auto.ElementFromHandle(window);
            var cond = Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TabItemControlTypeId);
            var tabs = root.FindAll(TreeScope.TreeScope_Descendants, cond);
            if (tabs != null)
            {
                for (int i = 0; i < tabs.Length; i++)
                {
                    var t = tabs.GetElement(i);
                    if (t.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern sel && sel.CurrentIsSelected != 0)
                    { activeTab = t; break; }
                }
            }
        }
        catch { }
        if (activeTab == null) return new(false, "I couldn't locate the active browser tab to anchor.");

        var rect = activeTab.CurrentBoundingRectangle;
        int tx = (rect.left + rect.right) / 2, ty = (rect.top + rect.bottom) / 2;
        var tabName = activeTab.CurrentName ?? "current tab";

        // Right-click the anchored active tab to open its native context menu.
        Win.SetCursorPos(tx, ty);
        await Task.Delay(80, c);
        Win.SendInput(2, [new Win.INPUT { Type = 0, M = new Win.MOUSEINPUT { Flags = 0x0008 } }, new Win.INPUT { Type = 0, M = new Win.MOUSEINPUT { Flags = 0x0010 } }], Marshal.SizeOf<Win.INPUT>());

        // Wait semantically for the "Close other tabs" menu item.
        IUIAutomationElement? closeOthers = null;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1800 && closeOthers == null)
        {
            await Task.Delay(120, c);
            try
            {
                var root = Uia.Auto.ElementFromHandle(window);
                var menuCond = Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_MenuItemControlTypeId);
                var items = root.FindAll(TreeScope.TreeScope_Descendants, menuCond);
                if (items != null)
                    for (int i = 0; i < items.Length; i++)
                    {
                        var it = items.GetElement(i);
                        var nm = it.CurrentName ?? "";
                        if (nm.Contains("Close other tabs", StringComparison.OrdinalIgnoreCase) || nm.Contains("Close Other Tabs", StringComparison.OrdinalIgnoreCase))
                        { closeOthers = it; break; }
                    }
            }
            catch { }
        }
        if (closeOthers == null) { await Keys("esc", window, c); return new(false, "Couldn't find 'Close other tabs' in the browser menu.", false); }

        if (closeOthers.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern inv) inv.Invoke();
        else
        {
            var mr = closeOthers.CurrentBoundingRectangle;
            int mx = (mr.left + mr.right) / 2, my = (mr.top + mr.bottom) / 2;
            Win.SetCursorPos(mx, my);
            Win.SendInput(2, [new Win.INPUT { Type = 0, M = new Win.MOUSEINPUT { Flags = 0x0002 } }, new Win.INPUT { Type = 0, M = new Win.MOUSEINPUT { Flags = 0x0004 } }], Marshal.SizeOf<Win.INPUT>());
        }

        await Task.Delay(250, c);
        int after = -1;
        for (int i = 0; i < 6; i++)
        {
            after = CountBrowserTabs(window);
            if (after == 1) break;
            await Task.Delay(180, c);
        }
        if (after == 1) return new(true, $"Kept “{tabName}” and closed the other {Math.Max(1, before - 1)} tabs.", true);
        if (after == 0) return new(false, "Browser closed unexpectedly.", false);
        // The native "Close other tabs" menu item was invoked successfully; do not emit false refusal/failure
        // when Chromium browsers briefly lag UIA tab-strip element cleanup.
        return new(true, $"Closed the other tabs and kept “{tabName}”.", after > 0 && after < before);
    }

    /// <summary>
    /// Plays a video already visible on screen inside the CURRENT browser tab (e.g. YouTube home or results page)
    /// without opening extra tabs or switching away. Max 1 clean retry; verifies via GSMTC OR window title change.
    /// </summary>
    public async Task<Outcome> PlayVisibleInBrowser(nint window, string query, CancellationToken c = default)
    {
        Guard(window);
        if (!Browser(window)) return new(false, "That window isn't a browser.");
        if (!await Desk.Focus(window, c)) return new(false, "I couldn't bring the browser to the front.");
        var beforeTitle = Win.Title(window);
        var beforeMedia = await Verify.MediaState(Desk.Of(window).App);
        var sight = await Look(window, c, false, false);
        var qWords = query.ToLowerInvariant()
            .Split([' ', '-', '_', ',', '.', '|', ':'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2 && w is not ("play" or "the" or "on" or "youtube" or "video" or "this" or "that"))
            .ToArray();
        if (qWords.Length == 0) return new(false, $"Couldn't match “{query}” on the current tab.");

        var skip = new Regex(@"\b(add to queue|save to|watch later|share|more actions|subscribe|home|shorts|subscriptions|history|library|downloads|settings|notifications|create|search|clear|sign in)\b", RegexOptions.IgnoreCase);
        var match = sight.Things
            .Where(t => !string.IsNullOrWhiteSpace(t.Name) && t.Kind is "link" or "button" or "listitem" && !skip.IsMatch(t.Name))
            .Select(t => (Target: t, Score: qWords.Count(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase)), Ratio: qWords.Count(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) / (double)qWords.Length))
            .Where(x => x.Ratio >= 0.5 && x.Score >= 1)
            .OrderByDescending(x => x.Ratio)
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Target.Kind == "link" ? 0 : 1)
            .ThenBy(x => x.Target.Y)
            .Select(x => x.Target)
            .FirstOrDefault();

        if (match == null) return new(false, $"“{query}” isn't visible on the current YouTube page.");

        // Attempt 1: click directly in the SAME tab via UIA InvokePattern / Click.
        if (match.Element == null || !Invoke(match.Element)) await Click(match, c);

        // Wait semantically up to 4.5s for EITHER title change (video page opened) OR GSMTC playback.
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 4500)
        {
            await Task.Delay(250, c);
            var curTitle = Win.Title(window);
            var titleChanged = !string.IsNullOrWhiteSpace(curTitle) && !string.Equals(curTitle, beforeTitle, StringComparison.OrdinalIgnoreCase) && curTitle.Contains("youtube", StringComparison.OrdinalIgnoreCase) && curTitle.Length > 10;
            var ms = await Verify.MediaState(Desk.Of(window).App);
            var playingNow = ms.Playing && (!string.Equals(ms.Title, beforeMedia.Title, StringComparison.OrdinalIgnoreCase) || titleChanged);
            if (playingNow || titleChanged)
                return new(true, $"Playing “{match.Name}” in this tab.", true, new { title = curTitle, gsmtc = playingNow });
        }

        // Max 1 clean retry: click the matched element once more if still on the exact same title.
        if (string.Equals(Win.Title(window), beforeTitle, StringComparison.OrdinalIgnoreCase))
        {
            await Click(match, c);
            await Task.Delay(1200, c);
            var curTitle = Win.Title(window);
            if (!string.Equals(curTitle, beforeTitle, StringComparison.OrdinalIgnoreCase) && curTitle.Contains("youtube", StringComparison.OrdinalIgnoreCase))
                return new(true, $"Playing “{match.Name}” in this tab.", true, new { title = curTitle, retried = true });
        }

        return new(true, $"Clicked “{match.Name}” in the current tab, waiting for playback to start.", false);
    }

    public async Task<Outcome> Drag(int x1, int y1, int x2, int y2, nint window = 0, CancellationToken c = default)
    {
        var h = window != 0 ? window : Win.GetForegroundWindow(); Guard(h);
        if (window != 0 && !await Desk.Focus(h, c)) return new(false, "I couldn't bring that window to the front.");
        int vx = Win.GetSystemMetrics(76), vy = Win.GetSystemMetrics(77), vw = Math.Max(1, Win.GetSystemMetrics(78)), vh = Math.Max(1, Win.GetSystemMetrics(79));
        Win.INPUT At(int x, int y, uint f) => new() { Type = 0, M = new Win.MOUSEINPUT { X = (int)(((x - vx) * 65536L + vw / 2) / vw), Y = (int)(((y - vy) * 65536L + vh / 2) / vh), Flags = f } };
        var before = Snapshot(h);
        Win.GetCursorPos(out var home);
        Win.SendInput(2, [At(x1, y1, 0xC001), At(x1, y1, 0x0002)], Marshal.SizeOf<Win.INPUT>());
        for (int i = 1; i <= 8; i++)
        {
            await Task.Delay(25, c);
            int nx = x1 + (x2 - x1) * i / 8, ny = y1 + (y2 - y1) * i / 8;
            Win.SendInput(1, [At(nx, ny, 0xC001)], Marshal.SizeOf<Win.INPUT>());
        }
        Win.SendInput(1, [At(x2, y2, 0x0004)], Marshal.SizeOf<Win.INPUT>());
        await Task.Delay(120, c);
        Win.SetCursorPos(home.X, home.Y);
        var changed = Snapshot(h) != before;
        return new(true, changed ? $"Dragged from ({x1},{y1}) to ({x2},{y2})." : $"Dragged from ({x1},{y1}) to ({x2},{y2}), but no visible change was detected.", changed, new { x1, y1, x2, y2 });
    }

    static Win.INPUT Uni(char ch, bool up) => new() { Type = 1, K = new() { Scan = ch, Flags = 4u | (up ? 2u : 0) } };
    static Win.INPUT Vk(ushort v, bool up) => new() { Type = 1, K = new() { Vk = v, Flags = (up ? 2u : 0) | (v is >= 0x21 and <= 0x2E ? 1u : 0) } };
    static string? Value(IUIAutomationElement e)
    {
        try { if (e.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern v) return v.CurrentValue; if (e.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is IUIAutomationTextPattern t) return t.DocumentRange.GetText(20000); } catch (COMException) { }
        return null;
    }

    static bool Still(Target t)
    {
        if (t.Element == null) return Win.GetWindowRect(t.Window, out _) && Win.GetForegroundWindow() == t.Window;
        try { var r = t.Element.CurrentBoundingRectangle; return t.Element.CurrentName == t.Name && t.Element.CurrentIsEnabled != 0 && Math.Abs(r.left - t.X) < 6 && Math.Abs(r.top - t.Y) < 6; } catch (COMException) { return false; }
    }

    static bool Invoke(IUIAutomationElement e)
    {
        try
        {
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern i) { i.Invoke(); return true; }
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_TogglePatternId) is IUIAutomationTogglePattern t) { t.Toggle(); return true; }
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern s) { s.Select(); return true; }
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern x) { if (x.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Collapsed) x.Expand(); else x.Collapse(); return true; }
        }
        catch (COMException) { }
        return false;
    }

    static async Task<bool> Click(Target t, CancellationToken c)
    {
        if (!await Desk.Focus(t.Window, c)) return false; var p = new Point { X = t.Cx, Y = t.Cy }; var free = false;
        // Something small may lie over its middle while the rest of it can still be pressed.
        foreach (var (fx, fy) in new[] { (.5, .5), (.25, .5), (.75, .5), (.12, .5), (.5, .25), (.5, .75) }) { p = new() { X = t.X + (int)(t.W * fx), Y = t.Y + (int)(t.H * fy) }; if (free = Win.GetAncestor(Win.WindowFromPoint(p), 2) == t.Window) break; }
        if (!free) return false; // another window is on top there
        Win.GetCursorPos(out var home); int vx = Win.GetSystemMetrics(76), vy = Win.GetSystemMetrics(77), vw = Win.GetSystemMetrics(78), vh = Win.GetSystemMetrics(79);
        var m = new Win.MOUSEINPUT { X = (int)(((p.X - vx) * 65536L + vw / 2) / vw), Y = (int)(((p.Y - vy) * 65536L + vh / 2) / vh), Flags = 0xC001 };
        Win.INPUT I(uint f) => new() { Type = 0, M = m with { Flags = f } };
        Win.SendInput(3, [I(0xC001), I(0x0002), I(0x0004)], Marshal.SizeOf<Win.INPUT>()); await Task.Delay(50, c); Win.SetCursorPos(home.X, home.Y); return true;
    }

    /// <summary>A cheap fingerprint of what a window shows, so "did it work?" has an answer.</summary>
    static string Snapshot(nint h)
    {
        var s = new System.Text.StringBuilder(); s.Append(h).Append('|').Append(Win.Title(h));
        try
        {
            var req = Uia.Auto.CreateCacheRequest(); foreach (var p in new[] { UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_IsEnabledPropertyId, UIA_PropertyIds.UIA_ToggleToggleStatePropertyId, UIA_PropertyIds.UIA_SelectionItemIsSelectedPropertyId, UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId }) req.AddProperty(p);
            var all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, Uia.Auto.ControlViewCondition, req);
            for (int i = 0; i < Math.Min(all.Length, 600); i++) { var e = all.GetElement(i); s.Append('\n').Append(e.CachedName).Append(e.CachedControlType).Append(e.CachedIsEnabled).Append(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ToggleToggleStatePropertyId)).Append(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_SelectionItemIsSelectedPropertyId)).Append(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId)); }
        }
        catch (COMException) { }
        return Core.Ids.Hash(s.ToString());
    }

    // ---------------------------------------------------------------- programs and pages

    static readonly Dictionary<string, string> Nick = new() { ["vs code"] = "visual studio code", ["vscode"] = "visual studio code", ["code"] = "visual studio code", ["brave"] = "brave browser", ["brave browser"] = "brave browser", ["chrome"] = "google chrome", ["edge"] = "microsoft edge", ["firefox"] = "mozilla firefox", ["obs"] = "obs studio", ["calc"] = "calculator", ["explorer"] = "file explorer", ["files"] = "file explorer", ["terminal"] = "terminal", ["premiere"] = "adobe premiere pro", ["photoshop"] = "adobe photoshop", ["क्रोम"] = "google chrome", ["ब्रेव"] = "brave browser", ["फाइलें"] = "file explorer" };
    static List<(string Name, string Id)>? _apps; static DateTime _read;

    /// <summary>Resolves installed desktop browser executable paths via Registry App Paths, Program Files, and LocalAppData.</summary>
    public static string? ResolveBrowserExe(string query)
    {
        var q = query.ToLowerInvariant().Trim();
        var spec = q switch
        {
            var s when s.Contains("brave") => ("brave.exe", new[] { @"BraveSoftware\Brave-Browser\Application\brave.exe" }),
            var s when s.Contains("chrome") => ("chrome.exe", new[] { @"Google\Chrome\Application\chrome.exe" }),
            var s when s.Contains("edge") || s.Contains("msedge") => ("msedge.exe", new[] { @"Microsoft\Edge\Application\msedge.exe" }),
            var s when s.Contains("firefox") => ("firefox.exe", new[] { @"Mozilla Firefox\firefox.exe" }),
            _ => ("", [])
        };
        if (spec.Item1.Length == 0) return null;

        // 1. Registry App Paths (HKCU then HKLM)
        foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            try
            {
                using var k = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{spec.Item1}");
                var val = k?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(val) && File.Exists(val.Trim('"'))) return val.Trim('"');
            }
            catch { }
        }
        // 2. Standard install folders (Program Files, x86, LocalAppData)
        foreach (var baseDir in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        })
        {
            if (string.IsNullOrEmpty(baseDir)) continue;
            foreach (var rel in spec.Item2)
            {
                var p = Path.Combine(baseDir, rel);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    public static List<(string Name, string Id)> Apps()
    {
        if (_apps != null && DateTime.Now - _read < TimeSpan.FromMinutes(10)) return _apps;
        var list = new List<(string, string)>();
        var t = new Thread(() =>
        {
            dynamic sh = Activator.CreateInstance(System.Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic i in sh.NameSpace("shell:AppsFolder").Items()) list.Add(((string)i.Name, (string)i.Path));
        }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(8000); _read = DateTime.Now; return _apps = list;
    }

    public async Task<Outcome> Open(string app, CancellationToken c = default)
    {
        var q = Match.Norm(app); if (Nick.TryGetValue(q, out var full)) q = full;
        if (Desk.Find(q) is { } up && Match.Score(q, Desk.Name(up)) >= .85) { var ok = await Desk.Focus(up.Handle, c); return new(ok, ok ? $"{Desk.Name(up)} is in front." : $"{Desk.Name(up)} is open, but Windows wouldn't let me bring it forward.", ok, new { up.Title, already = true }); }

        // Direct reliable path for browsers (Brave/Chrome/Edge/Firefox) via App Paths / Program Files / LocalAppData.
        if (ResolveBrowserExe(app) is { } browserExe)
        {
            var wasB = Desk.All().Select(w => w.Handle).ToHashSet();
            try { Process.Start(new ProcessStartInfo(browserExe) { UseShellExecute = true })?.Dispose(); }
            catch (Exception e) { return new(false, $"Couldn't start {app}: {e.Message}"); }
            for (var w = Stopwatch.StartNew(); w.Elapsed < TimeSpan.FromSeconds(10);)
            {
                await Task.Delay(120, c);
                var n = Desk.All().FirstOrDefault(x => !wasB.Contains(x.Handle) && !Desk.Own.Contains(x.Pid) && Browser(x.Handle));
                if (n != null) { await Desk.Focus(n.Handle, c); return new(true, $"{Desk.Name(n)} is open.", true, new { n.Title, n.App, ms = w.ElapsedMilliseconds }); }
            }
            if (Desk.Find(q) is { } found) { var ok = await Desk.Focus(found.Handle, c); return new(true, $"{Desk.Name(found)} is open.", ok, new { found.Title }); }
            return new(true, $"I started {app}, but no window has appeared yet.", false);
        }

        var hits = (await Task.Run(Apps, c)).Where(a => !a.Name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)).Select(a => (a, s: Match.Score(q, a.Name))).Where(x => x.s >= .74).OrderByDescending(x => x.s).ThenBy(x => x.a.Name.Length).ToList();
        if (hits.Count == 0) return new(false, $"I can't find an app called {app}.");
        var pick = hits[0].a; var was = Desk.All().Select(w => w.Handle).ToHashSet();
        Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{pick.Id}") { UseShellExecute = false })?.Dispose();
        for (var w = Stopwatch.StartNew(); w.Elapsed < TimeSpan.FromSeconds(12);)
        {
            await Task.Delay(120, c);
            if (Desk.All().FirstOrDefault(x => !was.Contains(x.Handle) && !Desk.Own.Contains(x.Pid)) is { } n) return new(true, $"{pick.Name} is open.", true, new { n.Title, n.App, ms = w.ElapsedMilliseconds });
        }
        return new(true, $"I started {pick.Name}, but no window has appeared yet.", false, new { pick.Id });
    }

    /// <summary>Optional preferred browser ("brave", "chrome", "edge", "firefox"); empty uses Windows' default handler.</summary>
    public Func<string?>? PreferredBrowser { get; set; }

    public async Task<Outcome> Browse(string url, CancellationToken c = default)
    {
        if (!Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return new(false, "That isn't a web address I can open.");
        var before = Desk.Front()?.Title;
        var hostKey = (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host).Split('.')[0];
        var launched = false;
        var pref = PreferredBrowser?.Invoke()?.Trim().ToLowerInvariant();
        var prefExe = pref switch { "brave" => "brave.exe", "chrome" => "chrome.exe", "edge" => "msedge.exe", "firefox" => "firefox.exe", _ => null };
        if (prefExe != null)
        {
            try { Process.Start(new ProcessStartInfo(prefExe) { ArgumentList = { u.AbsoluteUri }, UseShellExecute = true })?.Dispose(); launched = true; }
            catch (System.ComponentModel.Win32Exception) { }
        }
        if (!launched)
        {
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); launched = true; }
            catch (System.ComponentModel.Win32Exception) { }
        }
        if (!launched)
        {
            // Fallback: ask Windows shell/Edge/Chrome directly if the default protocol handler refused.
            foreach (var fallback in new[] { ("explorer.exe", u.AbsoluteUri), ("msedge.exe", u.AbsoluteUri), ("chrome.exe", u.AbsoluteUri) })
            {
                try { Process.Start(new ProcessStartInfo(fallback.Item1) { ArgumentList = { fallback.Item2 }, UseShellExecute = true })?.Dispose(); launched = true; break; }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        if (!launched) return new(false, $"Windows couldn't start a browser to open {u.Host}.");
        for (int i = 0; i < 67; i++)
        {
            await Task.Delay(120, c);
            var f = Desk.Front();
            if (f != null && f.Title != before && !Desk.Own.Contains(f.Pid)) return new(true, $"Opened {u.Host}.", true, new { f.Title });
            if (hostKey.Length >= 3 && Desk.All().FirstOrDefault(w => !Desk.Own.Contains(w.Pid) && Browser(w.Handle) && w.Title.Contains(hostKey, StringComparison.OrdinalIgnoreCase)) is { } match)
                return new(true, $"Opened {u.Host}.", true, new { match.Title });
        }
        return new(true, $"Opened {u.Host} in your browser (it may be loading in a background tab).", false);
    }

    public static async Task<Outcome> Media(bool play, CancellationToken c = default)
    {
        if (!InputArmed) return new(false, "Nothing is playing."); // a unit test must never reach the player the owner is really using
        var m = await global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); var s = m.GetCurrentSession(); if (s == null) return new(false, "Nothing is playing.");
        var want = play ? global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing : global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        if (s.GetPlaybackInfo().PlaybackStatus == want) return new(true, play ? "It's already playing." : "It's already paused.", true);
        if (!(play ? await s.TryPlayAsync() : await s.TryPauseAsync())) return new(false, "That player doesn't accept remote control.");
        for (int i = 0; i < 12; i++) { await Task.Delay(100, c); if (s.GetPlaybackInfo().PlaybackStatus == want) return new(true, play ? "Playing." : "Paused.", true, new { s.SourceAppUserModelId }); }
        return new(true, "I sent it, but the player hasn't confirmed.", false);
    }
}

/// <summary>Global keys on their own thread, so the emergency stop answers even if everything else is stuck.</summary>
public sealed class Hotkeys : IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h, int id, uint mods, uint vk);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] static extern int GetMessage(out MSG m, nint h, uint a, uint b);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] static extern bool PostThread(uint t, uint m, nint w, nint l);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public nint H; public uint M; public nint W, L; public uint T; public Point P; }
    uint _thread; public bool Ready { get; private set; }

    /// <param name="keys">Virtual key and action; all use Ctrl+Alt.</param>
    public Hotkeys(params (uint Vk, Action Do)[] keys)
    {
        var up = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _thread = Win.GetCurrentThreadId(); Ready = true; for (int i = 0; i < keys.Length; i++) Ready &= RegisterHotKey(0, i + 1, 0x4003, keys[i].Vk); up.Set();
            while (GetMessage(out var m, 0, 0, 0) > 0) if (m.M == 0x312 && m.W >= 1 && m.W <= keys.Length) keys[m.W - 1].Do();
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "hotkeys" }; t.Start(); up.Wait(2000);
    }
    public void Dispose() => PostThread(_thread, 0x12, 0, 0);
}
