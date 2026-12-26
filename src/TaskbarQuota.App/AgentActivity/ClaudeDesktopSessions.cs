using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TaskbarQuota.AgentActivity;

internal sealed record ClaudeDesktopSession(string Id, string Title, string? SshHost);

// Claude Desktop keeps a local transcript even for SSH sessions. Use the CLI session
// id to identify that mirror, and the title and host to correlate the sidebar link.
internal sealed class ClaudeDesktopSessions
{
    private readonly string[] _roots;
    private readonly Dictionary<string, (DateTime Written, ClaudeDesktopSession? Session)> _cache = new();
    private readonly Dictionary<string, ClaudeDesktopSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _nextScan;

    internal ClaudeDesktopSessions(params string[] roots)
    {
        _roots = roots.Length != 0 ? roots : [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Claude", "claude-code-sessions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude", "claude-code-sessions")
        ];
    }

    internal IReadOnlyDictionary<string, ClaudeDesktopSession> Read(DateTimeOffset now)
    {
        if (now < _nextScan) return _sessions;
        _nextScan = now.AddSeconds(4);
        _sessions.Clear();
        var seen = new HashSet<string>();
        foreach (var root in _roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2,
                    IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in new DirectoryInfo(root).EnumerateFiles("local_*.json", options)
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(100))
                {
                    seen.Add(file.FullName);
                    if (!_cache.TryGetValue(file.FullName, out var entry) || entry.Written != file.LastWriteTimeUtc)
                    {
                        try { _cache[file.FullName] = entry = (file.LastWriteTimeUtc, ReadSession(file)); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                        { /* Keep the previous entry during a partial write. */ }
                    }
                    if (entry.Session is { } session) _sessions.TryAdd(session.Id, session);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (var path in _cache.Keys.Where(p => !seen.Contains(p)).ToArray()) _cache.Remove(path);
        return _sessions;
    }

    private static ClaudeDesktopSession? ReadSession(FileInfo file)
    {
        if (file.Length > 8 * 1024 * 1024) return null;
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        static string? Field(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
                && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
        var id = Field(root, "cliSessionId");
        var title = Field(root, "title");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title)
            || root.TryGetProperty("isArchived", out var archived) && archived.ValueKind == JsonValueKind.True)
            return null;
        var host = root.TryGetProperty("sshConfig", out var ssh) ? Field(ssh, "sshHost") : null;
        return new(id, string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), host);
    }
}
