using System.Text;
using Itachi.Core;
using Itachi.Core.Mind;

namespace Itachi.Service;

public sealed record GoalStep(string Title, string Status, DateTimeOffset UpdatedAt);
public sealed record ActiveGoal(string Title, List<GoalStep> Steps, DateTimeOffset StartedAt, bool Active);

/// <summary>
/// Multi-Step Goal Mode: tracks an ordered checklist of steps for complex requests,
/// persists state locally in data\goal.json, and renders concise HUD progress cards.
/// </summary>
public static class GoalMode
{
    static readonly object Gate = new();
    static string FilePath => Path.Combine(Paths.Data, "goal.json");

    public static ActiveGoal? Load()
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath)) return null;
            try { return Json.Read<ActiveGoal>(File.ReadAllText(FilePath, Encoding.UTF8)); }
            catch { return null; }
        }
    }

    static void Save(ActiveGoal goal)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, Json.Write(goal), Encoding.UTF8);
        }
    }

    public static ActiveGoal Start(Kernel k, string title, IReadOnlyList<string> steps)
    {
        var now = k.Clock.Now;
        var list = steps
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Take(12)
            .Select((s, i) => new GoalStep(s, i == 0 ? "in_progress" : "pending", now))
            .ToList();
        if (list.Count == 0) throw new ArgumentException("Provide at least one step for the goal.");
        var goal = new ActiveGoal(title.Trim(), list, now, true);
        Save(goal);
        return goal;
    }

    public static ActiveGoal UpdateStep(Kernel k, int index1Based, string status)
    {
        var goal = Load() ?? throw new InvalidOperationException("No active goal. Start one with goal_start first.");
        var idx = index1Based - 1;
        if (idx < 0 || idx >= goal.Steps.Count)
            throw new ArgumentOutOfRangeException(nameof(index1Based), $"Step number must be between 1 and {goal.Steps.Count}.");
        var norm = status.Trim().ToLowerInvariant();
        if (norm is not ("pending" or "in_progress" or "done" or "failed" or "skipped"))
            throw new ArgumentException("Status must be pending, in_progress, done, failed, or skipped.");

        var now = k.Clock.Now;
        goal.Steps[idx] = goal.Steps[idx] with { Status = norm, UpdatedAt = now };

        // Auto-advance the next pending step to in_progress when the current one finishes cleanly.
        if (norm is "done" or "skipped")
        {
            var next = goal.Steps.FindIndex(s => s.Status == "pending");
            if (next >= 0)
                goal.Steps[next] = goal.Steps[next] with { Status = "in_progress", UpdatedAt = now };
        }

        var stillActive = goal.Steps.Any(s => s.Status is "pending" or "in_progress");
        var updated = goal with { Active = stillActive };
        Save(updated);
        return updated;
    }

    public static void Stop()
    {
        var goal = Load();
        if (goal == null) return;
        Save(goal with { Active = false });
    }

    public static string Format(ActiveGoal? goal)
    {
        if (goal == null) return "No goal recorded.";
        var done = goal.Steps.Count(s => s.Status == "done");
        var sb = new StringBuilder();
        sb.AppendLine($"Goal: {goal.Title} ({done}/{goal.Steps.Count} done, {(goal.Active ? "active" : "finished")})");
        for (int i = 0; i < goal.Steps.Count; i++)
        {
            var s = goal.Steps[i];
            var badge = s.Status switch
            {
                "done" => "[x]",
                "in_progress" => "[>]",
                "failed" => "[!]",
                "skipped" => "[-]",
                _ => "[ ]",
            };
            sb.AppendLine($"  {i + 1}. {badge} {s.Title} ({s.Status})");
        }
        return sb.ToString().TrimEnd();
    }

    public static Scene ToScene(ActiveGoal goal)
    {
        var done = goal.Steps.Count(s => s.Status == "done");
        var items = goal.Steps
            .Select((s, i) => new FactItem($"{i + 1}. {s.Status.ToUpperInvariant()}", s.Title))
            .ToArray();
        return new Scene("task", [new Headline($"{goal.Title} ({done}/{goal.Steps.Count})"), new Facts(items)], "Goal Mode", 30);
    }
}
