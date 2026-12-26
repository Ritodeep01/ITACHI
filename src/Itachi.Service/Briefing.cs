using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Itachi.Core;
using Itachi.Core.Planning;

namespace Itachi.Service;

/// <summary>
/// Builds a concise, spoken-ready morning, evening, or status briefing combining
/// weather, plan/tasks, pending approvals, PC health, and Second Brain stats.
/// All local checks are instant; weather uses a short timeout so briefings never lag.
/// </summary>
public static class Briefing
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static async Task<string> Build(Kernel k, string mode = "status", CancellationToken c = default)
    {
        var now = k.Clock.Now;
        var m = (mode ?? "status").Trim().ToLowerInvariant();
        if (m is not ("morning" or "evening" or "status"))
            m = now.LocalDateTime.Hour < 12 ? "morning" : now.LocalDateTime.Hour >= 17 ? "evening" : "status";

        var sb = new StringBuilder();
        var title = m switch { "morning" => "Morning briefing", "evening" => "Evening briefing", _ => "System briefing" };
        sb.AppendLine($"{title} — {now.LocalDateTime:dddd d MMMM yyyy, h:mm tt}");

        // Weather (bounded timeout so slow networks never stall the briefing).
        var city = k.Settings.Get("city");
        if (!string.IsNullOrWhiteSpace(city))
        {
            try
            {
                using var wcts = CancellationTokenSource.CreateLinkedTokenSource(c);
                wcts.CancelAfter(TimeSpan.FromSeconds(5));
                var w = await Sky.Look(city, wcts.Token);
                if (w != null)
                {
                    var range = w.Days.Any() ? $" (today {w.Days[0].Min:0}–{w.Days[0].Max:0}°C, {w.Days[0].Rain}% rain)" : "";
                    sb.AppendLine($"Weather: {w.Place} {w.Temp:0}°C, {Sky.Words(w.Code)}{range}.");
                }
            }
            catch (Exception e) when (e is OperationCanceledException or HttpRequestException) { }
        }

        // Tasks & plan
        var plan = k.Plan();
        var active = plan.Outlooks.Where(o => o.Task.Actor == Actor.Owner && o.Task.Status != Status.Done && o.Task.Status != Status.Dropped).ToList();
        var overdue = active.Count(o => o.Late);
        var pending = k.Guardian.Pending().Count;
        if (active.Count == 0)
            sb.AppendLine("Plan: No open tasks recorded.");
        else
        {
            var top = active.OrderBy(o => o.MustStart ?? o.Finish).Take(4).Select(o => o.Task.Title);
            sb.AppendLine($"Plan: {active.Count} open ({overdue} late). Next: {string.Join("; ", top)}.");
        }
        sb.AppendLine($"Approvals pending: {pending}.");

        // PC Health
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        var ramText = "unknown";
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            var usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024 * 1024);
            var totalGb = mem.ullTotalPhys / (1024.0 * 1024 * 1024);
            ramText = $"{usedGb:0.0}/{totalGb:0.0} GB ({mem.dwMemoryLoad}%)";
        }
        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var di = new DriveInfo(sysDrive);
        var freeGb = di.IsReady ? di.AvailableFreeSpace / (1024.0 * 1024 * 1024) : 0;
        var coreMb = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024);
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        sb.AppendLine($"PC health: RAM {ramText}, {sysDrive.TrimEnd('\\')} {freeGb:0} GB free, uptime {(int)uptime.TotalHours}h {uptime.Minutes}m, ITACHI Core {coreMb:0} MB.");

        // Second Brain summary
        var (noteCount, latestName, latestAt) = SecondBrain.Stats(k);
        if (noteCount > 0)
            sb.AppendLine($"Second Brain: {noteCount} note{(noteCount == 1 ? "" : "s")} (latest: {latestName?.Replace('\\', '/')} on {latestAt:d MMM}).");

        return sb.ToString().TrimEnd();
    }
}
