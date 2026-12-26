using System.Text;
using System.Text.RegularExpressions;
using Itachi.Core;

namespace Itachi.Service;

/// <summary>
/// Obsidian-compatible local Markdown Second Brain.
/// Layout: AGENTS.md (owner rules/profile), _context\ (editable notes), _raw\ (read-only), _research\ (saved research).
/// All access is strictly path-jailed inside the configured brain folder; _raw\ is read-only to tools.
/// </summary>
public static class SecondBrain
{
    public static string Root(Kernel k)
    {
        var custom = k.Settings.Get("brain.folder");
        var dir = !string.IsNullOrWhiteSpace(custom) ? custom.Trim() : Path.Combine(Paths.Data, "brain");
        EnsureLayout(dir);
        return Path.GetFullPath(dir);
    }

    public static void EnsureLayout(string root)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "_context"));
        Directory.CreateDirectory(Path.Combine(root, "_raw"));
        Directory.CreateDirectory(Path.Combine(root, "_research"));
        var agents = Path.Combine(root, "AGENTS.md");
        if (!File.Exists(agents))
        {
            File.WriteAllText(agents,
                """
                # AGENTS.md — ITACHI Second Brain

                This folder is your local, Obsidian-compatible Second Brain.

                - `_context\` — Editable context notes (goals, projects, routines, preferences).
                - `_raw\` — **Read-only** reference material (ITACHI will never overwrite or delete files here).
                - `_research\` — Research notes and summaries written by ITACHI.
                """, Encoding.UTF8);
        }
    }

    static string ResolveSafe(string root, string relPath)
    {
        var clean = relPath.Trim().Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        if (clean.Length == 0) throw new ArgumentException("A relative path inside the Second Brain is required.");
        if (Path.IsPathRooted(clean) || clean.Contains(".."))
            throw new ArgumentException("Paths must stay inside the Second Brain folder.");
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, clean));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Paths must stay inside the Second Brain folder.");
        return full;
    }

    static bool IsRawPath(string root, string fullPath)
    {
        var rawDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, "_raw"))) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rawDir, StringComparison.OrdinalIgnoreCase);
    }

    public static (int Count, string? LatestName, DateTime? LatestAt) Stats(Kernel k)
    {
        var root = Root(k);
        var files = Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        return files.Count == 0
            ? (0, null, null)
            : (files.Count, Path.GetRelativePath(root, files[0].FullName), files[0].LastWriteTime);
    }

    public static string List(Kernel k, string? subfolder = null)
    {
        var root = Root(k);
        var baseDir = string.IsNullOrWhiteSpace(subfolder) ? root : ResolveSafe(root, subfolder);
        if (!Directory.Exists(baseDir)) return $"Folder “{subfolder}” doesn't exist in your Second Brain.";
        var files = Directory.EnumerateFiles(baseDir, "*.md", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .Select(p =>
            {
                var fi = new FileInfo(p);
                var rel = Path.GetRelativePath(root, p).Replace('\\', '/');
                var ro = IsRawPath(root, p) ? " [read-only]" : "";
                return $"{rel} ({Math.Max(1, fi.Length / 1024)} KB, updated {fi.LastWriteTime:d MMM yyyy}){ro}";
            })
            .ToList();
        return files.Count == 0
            ? $"Second Brain ({root}) has no markdown notes in that folder yet."
            : $"Second Brain ({root}):\n" + string.Join("\n", files);
    }

    public static string Read(Kernel k, string relPath)
    {
        var root = Root(k);
        var full = ResolveSafe(root, relPath);
        if (!File.Exists(full)) return $"Note “{relPath}” was not found in your Second Brain.";
        var text = File.ReadAllText(full, Encoding.UTF8);
        if (text.Length > 12000) text = text[..12000] + "\n\n[Truncated to 12,000 characters.]";
        return Redact.Clean(text);
    }

    public static string Write(Kernel k, string relPath, string content, bool append = false)
    {
        var root = Root(k);
        var normalized = relPath.Trim().Replace('\\', '/');
        if (!normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) normalized += ".md";
        var full = ResolveSafe(root, normalized);
        if (IsRawPath(root, full))
            return "NOT DONE. `_raw/` is strictly read-only so your original reference notes are never modified.";
        if (Regex.IsMatch(content, @"\b(sk|gsk|AIza)[A-Za-z0-9_\-]{12,}\b"))
            return "NOT DONE. Refusing to write what looks like an API key or secret into your Second Brain.";

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (append && File.Exists(full))
            File.AppendAllText(full, "\n\n" + content.Trim() + "\n", Encoding.UTF8);
        else
            File.WriteAllText(full, content.Trim() + "\n", Encoding.UTF8);

        var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        return $"{(append ? "Appended to" : "Saved")} Second Brain note: {rel}";
    }
}
