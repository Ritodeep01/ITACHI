using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Core.Store;
using Itachi.Hands;

namespace Itachi.Service;

/// <summary>
/// Instant, 100% local desktop & browser command engine.
/// Handles everyday compound desktop actions (open+type, type-in-app, search/play-in-app, click-in-app, press-shortcut)
/// in milliseconds without waiting on any cloud LLM, going cleanly through Guardian + Hands + verification.
/// </summary>
public static class DesktopDirect
{
    static readonly Regex OpenAndType = new(
        @"^(?:open|launch|focus|switch to|bring up)\s+(?<app>.+?)\s+(?:and|then|,)\s+(?:type|write|enter)\s*:?\s*(?<text>.+?)(?<submit>\s+(?:and\s+)?(?:press\s+enter|hit\s+enter|send|submit))?[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex TypeInApp = new(
        @"^(?:type|write)\s*:?\s*(?<text>.+?)\s+(?:in|into|on)\s+(?<app>[A-Za-z0-9 ._+\-]+?)(?<submit>\s+(?:and\s+)?(?:press\s+enter|hit\s+enter|send|submit))?[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex TypeActive = new(
        @"^(?:type|write)\s*:?\s*(?<text>.+?)(?<submit>\s+(?:and\s+)?(?:press\s+enter|hit\s+enter|send|submit))?[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex PlayOrSearchInApp = new(
        @"^(?<verb>play|search(?:\s+for)?)\s+(?<query>.+?)\s+(?:in|on)\s+(?<app>spotify|youtube|brave|chrome|edge|firefox|discord|slack|notion|teams|vlc|explorer|file explorer|files|notepad|vscode|vs code)[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex OpenAndSearchOrPlay = new(
        @"^(?:open|launch|focus)\s+(?<app>spotify|discord|slack|notion|teams|vlc|brave|chrome|edge|firefox|explorer|file explorer)\s+(?:and|then|,)\s+(?<verb>play|search(?:\s+for)?)\s+(?<query>.+?)[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex HotkeyMatch = new(
        @"^(?:press|hit)\s+(?<keys>(?:(?:ctrl|alt|shift)\s*\+\s*)*[a-z0-9]+|f[1-9]|f1[0-2]|enter|esc|escape|space|tab|backspace|delete|home|end|up|down|left|right)(?:\s+(?:in|on)\s+(?<app>[A-Za-z0-9 ._+\-]+))?[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex ClickMatch = new(
        @"^(?:click|tap|press)\s+(?:on\s+|the\s+)?(?<label>.+?)(?:\s+(?:button|link|tab|item))?(?:\s+(?:in|on)\s+(?<app>[A-Za-z0-9 ._+\-]+))?[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex CloseOtherTabsRx = new(
        @"^(?:keep (?:only )?this tab(?: and)? )?(?:close|shut) (?:all )?(?:the )?other tabs?(?:\s+(?:in|on)\s+(?<app>brave|chrome|edge|firefox|opera|vivaldi))?[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex PlaySpotifyBare = new(
        @"^play\s+(?<query>(?!it\b|this\b|that\b|the\s+(?:video|music|song|next|previous|last)\b|next\b|previous\b|last\b|again\b|pause\b|resume\b).{2,100}?)[.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly HashSet<string> SafeKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "enter", "esc", "escape", "space", "tab", "backspace", "delete", "home", "end",
        "up", "down", "left", "right", "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12"
    };

    public static async Task<Reply?> TryRun(Kernel k, Assistant a, string rawText, string lang, CancellationToken c)
    {
        if (!HandsService.InputArmed) return null;
        var text = rawText.Trim();
        if (text.Length < 4 || text.Length > 400) return null;

        // 0. Deterministic safe browser tab management ("keep this tab and close the other tabs").
        if (CloseOtherTabsRx.Match(text) is { Success: true } mt)
        {
            var app = mt.Groups["app"].Value.Trim();
            var win = string.IsNullOrEmpty(app) ? Desk.All().FirstOrDefault(w => HandsService.Browser(w.Handle)) : ResolveWindow(app);
            if (win == null || !HandsService.Browser(win.Handle))
                return new("No browser window is open to manage tabs.", null, lang, "browser.tabs", Ok: false);
            var n = Desk.Name(win);
            var res = await a.Act("window.manage", new { app = n, op = "close_other_tabs" }, $"Close other tabs in {n}", text, t => k.Hands.CloseOtherTabs(win.Handle, t), lang, Origin.Owner, named: true, c: c);
            return res with { Intent = "browser.tabs" };
        }

        // 1. "Open <app> and type[:] <text> [and press enter]"
        if (OpenAndType.Match(text) is { Success: true } m1)
        {
            var app = m1.Groups["app"].Value.Trim();
            var toType = m1.Groups["text"].Value.Trim().Trim('"', '\'', '“', '”');
            var submit = m1.Groups["submit"].Success;
            if (toType.Length == 0 || app.Length == 0) return null;
            return await RunOpenAndType(k, a, app, toType, submit, text, lang, c);
        }

        // 2. "Open <app> and play/search <query>"
        if (OpenAndSearchOrPlay.Match(text) is { Success: true } m2)
        {
            var app = m2.Groups["app"].Value.Trim();
            var play = m2.Groups["verb"].Value.StartsWith("play", StringComparison.OrdinalIgnoreCase);
            var query = m2.Groups["query"].Value.Trim();
            if (query.Length == 0) return null;
            return await RunSearchAndPlay(k, a, app, query, play, text, lang, c);
        }

        // 3. "Play/Search <query> in/on <app>"
        if (PlayOrSearchInApp.Match(text) is { Success: true } m3)
        {
            var app = m3.Groups["app"].Value.Trim();
            var play = m3.Groups["verb"].Value.StartsWith("play", StringComparison.OrdinalIgnoreCase);
            var query = m3.Groups["query"].Value.Trim();
            // Let "search google for ..." / "search youtube for ..." stay on their dedicated fast-path.
            if (app.Equals("youtube", StringComparison.OrdinalIgnoreCase) && !play) return null;
            if (query.Length == 0) return null;
            return await RunSearchAndPlay(k, a, app, query, play, text, lang, c);
        }

        // 3b. Bare "play <title>" -> if YouTube is already open in front, play visible video in the SAME tab first;
        // otherwise route deterministically to Spotify (never lets LLM improvise raw clicks or queue).
        if (PlaySpotifyBare.Match(text) is { Success: true } m3b)
        {
            var q = m3b.Groups["query"].Value.Trim();
            if (Desk.Working() is { } wk && HandsService.Browser(wk.Handle) && wk.Title.Contains("youtube", StringComparison.OrdinalIgnoreCase))
            {
                var ytRes = await a.Act("input.act", new { app = Desk.Name(wk), playVisible = q }, $"Play “{q}” in current YouTube tab", text, t => k.Hands.PlayVisibleInBrowser(wk.Handle, q, t), lang, Origin.Owner, named: true, c: c);
                if (ytRes.Ok) return ytRes with { Intent = "youtube.inpage" };
            }
            if (!q.Contains("youtube", StringComparison.OrdinalIgnoreCase) && !q.Contains("video", StringComparison.OrdinalIgnoreCase))
                return await RunSearchAndPlay(k, a, "spotify", q, true, text, lang, c);
        }

        // 4. "Type <text> in/into <app> [and press enter]"
        if (TypeInApp.Match(text) is { Success: true } m4)
        {
            var app = m4.Groups["app"].Value.Trim();
            var toType = m4.Groups["text"].Value.Trim().Trim('"', '\'', '“', '”');
            var submit = m4.Groups["submit"].Success;
            if (toType.Length > 0 && app.Length > 0)
                return await RunOpenAndType(k, a, app, toType, submit, text, lang, c);
        }

        // 5. "Press <shortcut/key> [in <app>]"
        if (HotkeyMatch.Match(text) is { Success: true } m5)
        {
            var rawKeys = Regex.Replace(m5.Groups["keys"].Value.Trim(), @"\s*\+\s*", "+").ToLowerInvariant();
            if (rawKeys == "escape") rawKeys = "esc";
            if (rawKeys.Contains('+') || SafeKeys.Contains(rawKeys))
            {
                var app = m5.Groups["app"].Value.Trim();
                var win = ResolveWindow(app);
                if (win == null && app.Length > 0) return new($"{app} isn't open right now.", null, lang, "desktop.key", Ok: false);
                var appLabel = win != null ? Desk.Name(win) : "active window";
                return await a.Act("view.scroll", new { app = appLabel, keys = rawKeys }, $"Press {rawKeys} in {appLabel}", text, t => k.Hands.Keys(rawKeys, win?.Handle ?? 0, t), lang, Origin.Owner, c: c);
            }
        }

        // 6. "Type <text> [and press enter]" into currently active window
        if (TypeActive.Match(text) is { Success: true } m6)
        {
            var toType = m6.Groups["text"].Value.Trim().Trim('"', '\'', '“', '”');
            var submit = m6.Groups["submit"].Success;
            if (toType.Length > 0 && Desk.Working() is { } wk && !Desk.Own.Contains(wk.Pid))
            {
                var r = await a.Act("input.act", new { app = Desk.Name(wk), type = toType }, $"Type in {Desk.Name(wk)}", text, t => k.Hands.Type(toType, null, wk.Handle, t), lang, Origin.Owner, c: c);
                if (submit && r.Ok)
                {
                    await Task.Delay(80, c);
                    await a.Act("view.scroll", new { app = Desk.Name(wk), keys = "enter" }, $"Press enter in {Desk.Name(wk)}", text, t => k.Hands.Keys("enter", wk.Handle, t), lang, Origin.Owner, c: c);
                }
                return r with { Intent = "desktop.type" };
            }
        }

        // 7. "Click/Tap/Press <label> [in <app>]"
        if (ClickMatch.Match(text) is { Success: true } m7)
        {
            var label = m7.Groups["label"].Value.Trim().Trim('"', '\'', '“', '”');
            var app = m7.Groups["app"].Value.Trim();
            if (label.Length is >= 2 and <= 80 && !Onscreen.Grave(label, "button"))
            {
                var win = ResolveWindow(app);
                if (win == null) return new(app.Length > 0 ? $"{app} isn't open right now." : "No window is open to click in.", null, lang, "desktop.click", Ok: false);
                var appLabel = Desk.Name(win);
                if (Desk.Front()?.Handle != win.Handle) await Desk.Focus(win.Handle, c);
                var (target, others, _) = await k.Hands.Hunt(label, win.Handle, 2, c);
                if (target == null)
                    return new(others.Count > 1 ? $"Found multiple matches for “{label}” in {appLabel}: {string.Join(", ", others.Take(4).Select(o => o.Name))}." : $"I couldn't find “{label}” in {appLabel}.", null, lang, "desktop.click", Ok: false);
                var r = await a.Act("input.act", new { app = appLabel, press = target.Name }, $"Press “{target.Name}” in {appLabel}", text, t => k.Hands.Press(target, t), lang, Origin.Owner, named: true, c: c);
                return r with { Intent = "desktop.click" };
            }
        }

        return null;
    }

    static Win32Window? ResolveWindow(string app)
    {
        if (string.IsNullOrWhiteSpace(app)) return Desk.Working();
        var w = Desk.Find(app);
        if (w != null && (!Desk.Own.Contains(w.Pid) || HandsService.IsSettingsWindow(w))) return w;
        if (app.Contains("setting", StringComparison.OrdinalIgnoreCase))
            return Desk.All().FirstOrDefault(HandsService.IsSettingsWindow);
        return null;
    }

    static async Task<Reply> RunOpenAndType(Kernel k, Assistant a, string app, string toType, bool submit, string trigger, string lang, CancellationToken c)
    {
        k.Hands.ClearSight();
        var win = ResolveWindow(app);
        if (win == null)
        {
            var opened = await a.Act("app.launch", new { app }, $"Open {app}", trigger, t => k.Hands.Open(app, t), lang, Origin.Owner, c: c);
            if (!opened.Ok) return opened with { Intent = "desktop.open_type" };
            for (int i = 0; i < 20 && win == null; i++) { await Task.Delay(200, c); win = ResolveWindow(app); }
            if (win == null) return new($"Opened {app}, but couldn't find its window to type into.", null, lang, "desktop.open_type", Ok: false);
            await Task.Delay(400, c);
        }
        else
        {
            await Desk.Focus(win.Handle, c);
            await Task.Delay(180, c);
        }

        var appLabel = Desk.Name(win);
        var typed = await a.Act("input.act", new { app = appLabel, type = toType }, $"Type in {appLabel}", trigger, t => k.Hands.Type(toType, null, win.Handle, t), lang, Origin.Owner, named: true, c: c);
        if (!typed.Ok) return typed with { Intent = "desktop.open_type" };

        if (submit)
        {
            await Task.Delay(80, c);
            await a.Act("view.scroll", new { app = appLabel, keys = "enter" }, $"Press enter in {appLabel}", trigger, t => k.Hands.Keys("enter", win.Handle, t), lang, Origin.Owner, c: c);
            return new($"Opened {appLabel}, typed it, and pressed Enter.", null, lang, "desktop.open_type", Ok: true);
        }
        return new($"Typed in {appLabel}.", null, lang, "desktop.open_type", Ok: true);
    }

    static async Task<Reply> RunSearchAndPlay(Kernel k, Assistant a, string app, string query, bool play, string trigger, string lang, CancellationToken c)
    {
        k.Hands.ClearSight();
        var win = ResolveWindow(app);
        if (win == null)
        {
            var opened = await a.Act("app.launch", new { app }, $"Open {app}", trigger, t => k.Hands.Open(app, t), lang, Origin.Owner, c: c);
            if (!opened.Ok) return opened with { Intent = "desktop.search_play" };
            for (int i = 0; i < 25 && win == null; i++) { await Task.Delay(200, c); win = ResolveWindow(app); }
            if (win == null) return new($"Opened {app}, but its window didn't appear yet.", null, lang, "desktop.search_play", Ok: false);
            await Task.Delay(500, c);
        }
        var appLabel = Desk.Name(win);
        var res = await a.Act("input.act", new { app = appLabel, search = query, play }, $"{(play ? "Play" : "Search")} “{query}” in {appLabel}", trigger, t => k.Hands.SearchAndPlay(win.Handle, query, play, t), lang, Origin.Owner, named: true, c: c);
        return res with { Intent = "desktop.search_play" };
    }
}
