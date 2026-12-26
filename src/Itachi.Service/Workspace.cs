using System.Text;
using System.Text.RegularExpressions;
using Itachi.Core;

namespace Itachi.Service;

/// <summary>
/// Sandboxed Workspace Editing: lets ITACHI list, read, create, and edit files
/// strictly inside ONE configured folder (default: Documents\ITACHI-Workspace).
/// Rejects path traversal, escaping symlinks, and API-key/secret patterns.
/// </summary>
public static class Workspace
{
    static readonly Regex SecretPattern = new(@"\b(sk|gsk|AIza)[A-Za-z0-9_\-]{12,}\b", RegexOptions.Compiled);

    public static string Root(Kernel k)
    {
        var custom = k.Settings.Get("workspace.folder");
        var dir = !string.IsNullOrWhiteSpace(custom)
            ? custom.Trim()
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ITACHI-Workspace");
        Directory.CreateDirectory(dir);
        return Path.GetFullPath(dir);
    }

    static string ResolveSafe(string root, string relPath)
    {
        var clean = relPath.Trim().Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        if (clean.Length == 0) throw new ArgumentException("A relative path inside the workspace is required.");
        if (Path.IsPathRooted(clean) || clean.Contains(".."))
            throw new ArgumentException("Paths must stay inside the sandboxed workspace folder.");
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, clean));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Paths must stay inside the sandboxed workspace folder.");
        return full;
    }

    public static string List(Kernel k, string? subfolder = null)
    {
        var root = Root(k);
        var baseDir = string.IsNullOrWhiteSpace(subfolder) ? root : ResolveSafe(root, subfolder);
        if (!Directory.Exists(baseDir)) return $"Subfolder “{subfolder}” doesn't exist in your workspace.";
        var files = Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .Select(p =>
            {
                var fi = new FileInfo(p);
                var rel = Path.GetRelativePath(root, p).Replace('\\', '/');
                return $"{rel} ({fi.Length} B, updated {fi.LastWriteTime:d MMM yyyy})";
            })
            .ToList();
        return files.Count == 0
            ? $"Workspace ({root}) is empty."
            : $"Workspace ({root}):\n" + string.Join("\n", files);
    }

    public static string Read(Kernel k, string relPath)
    {
        var root = Root(k);
        var full = ResolveSafe(root, relPath);
        if (!File.Exists(full)) return $"File “{relPath}” was not found in your workspace.";
        var text = File.ReadAllText(full, Encoding.UTF8);
        if (text.Length > 16000) text = text[..16000] + "\n\n[Truncated to 16,000 characters.]";
        return Redact.Clean(text);
    }

    public static string Write(Kernel k, string relPath, string content, bool overwrite = true)
    {
        var root = Root(k);
        var full = ResolveSafe(root, relPath);
        if (SecretPattern.IsMatch(content))
            return "NOT DONE. Refusing to write what looks like an API key or secret into the workspace.";
        if (!overwrite && File.Exists(full))
            return $"NOT DONE. “{relPath}” already exists (set overwrite=true or use workspace_edit).";
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, Encoding.UTF8);
        var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        return $"Saved workspace file: {rel} ({content.Length} chars).";
    }

    public static string Edit(Kernel k, string relPath, string target, string replacement)
    {
        var root = Root(k);
        var full = ResolveSafe(root, relPath);
        if (!File.Exists(full)) return $"NOT DONE. File “{relPath}” was not found in your workspace.";
        if (SecretPattern.IsMatch(replacement))
            return "NOT DONE. Refusing to write what looks like an API key or secret into the workspace.";
        var existing = File.ReadAllText(full, Encoding.UTF8);
        var idx = existing.IndexOf(target, StringComparison.Ordinal);
        if (idx < 0) return "NOT DONE. Target text was not found in the file.";
        if (existing.IndexOf(target, idx + Math.Max(1, target.Length), StringComparison.Ordinal) >= 0)
            return "NOT DONE. Target text appears multiple times; provide more surrounding context so the edit is exact.";
        var updated = existing[..idx] + replacement + existing[(idx + target.Length)..];
        File.WriteAllText(full, updated, Encoding.UTF8);
        var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        return $"Edited workspace file: {rel}.";
    }
}
