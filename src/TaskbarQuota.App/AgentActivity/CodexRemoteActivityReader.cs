using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;
using TaskbarQuota.Usage;
using TaskbarQuota.Localization;

namespace TaskbarQuota.AgentActivity;

/// <summary>
/// Reads Codex Desktop's remote thread index and short-lived activity signals. Desktop
/// logs are best-effort: losing events must never imply success or permanent liveness.
/// </summary>
internal sealed class CodexRemoteActivityReader
{
    private static TimeSpan History => AgentActivityService.IdleRetention;
    private readonly string _home;
    private readonly string[] _logRoots;
    private readonly Dictionary<string, long> _positions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Signal> _events = new();
    private readonly Dictionary<string, DateTimeOffset> _disconnected = new();
    private DateTimeOffset _nextRead;
    private List<RemoteThread> _threads = new();

    private enum Kind { Started, Progress, TurnEnded, Interrupted, Archived, Failed }
    private sealed record Signal(Kind Kind, DateTimeOffset At);
    private sealed record Project(string Host, string Path, string Label);
    private sealed record RemoteThread(string Host, string Id, string Project, string Title);

    public CodexRemoteActivityReader() : this(
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home
            ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"),
        DefaultLogRoots()) { }

    internal CodexRemoteActivityReader(string home, params string[] logRoots)
    {
        _home = home;
        _logRoots = logRoots;
    }

    private static string[] DefaultLogRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return [
            Path.Combine(local, "Packages", "OpenAI.Codex_2p2nqsd0c76g0", "LocalCache", "Local", "Codex", "Logs"),
            Path.Combine(local, "Codex", "Logs")
        ];
    }

    internal AgentActivityItem[] Scan(DateTimeOffset now, CancellationToken token = default)
    {
        if (now >= _nextRead)
        {
            _nextRead = now.AddSeconds(10);
            try { _threads = ReadCatalog(token); }
            catch (Exception e) when (IsReadError(e)) { _threads.Clear(); }
        }

        if (_threads.Count == 0)
        {
            _events.Clear();
            _positions.Clear();
            _disconnected.Clear();
            return [];
        }

        foreach (var id in _events.Where(p => now - p.Value.At > History).Select(p => p.Key).ToArray())
            _events.Remove(id);
        foreach (var host in _disconnected.Where(p => now - p.Value > History).Select(p => p.Key).ToArray())
            _disconnected.Remove(host);

        ReadChanges(now, token);
        var items = new List<AgentActivityItem>();
        foreach (var t in _threads)
        {
            // Catalog presence, an interruption, or a lost connection cannot tell us
            // whether a particular turn is running, idle, or finished.
            if (!_events.TryGetValue(t.Id, out var signal) || signal.Kind is Kind.Archived or Kind.Interrupted)
                continue;
            var at = signal.At;
            if (at > now.AddSeconds(5) || now - at > History) continue;
            bool disconnected = _disconnected.TryGetValue(t.Host, out var lost) && at <= lost;
            if (disconnected) continue;
            // A turn ends while the same conversation can still accept input.
            var status = signal.Kind == Kind.Failed ? AgentActivityStatus.Failed
                : AgentActivityScanner.SessionStatus(true, false, at, now);
            var step = status switch
            {
                AgentActivityStatus.Failed => Loc.Get("Custom_StartFailed"),
                AgentActivityStatus.Working when signal.Kind == Kind.TurnEnded => Loc.Get("Custom_Received"),
                _ => string.Empty
            };
            items.Add(new AgentActivityItem($"codex-remote:{t.Host}:{t.Id}", ProviderId.Codex,
                t.Title.Length > 0 ? t.Title : Loc.Get("Custom_Untitled"), step, status, at, at, ThreadId: t.Id) { RemoteProject = t.Project });
        }
        return items.OrderByDescending(x => x.IsLive).ThenByDescending(x => x.UpdatedAt).Take(20).ToArray();
    }

    private static bool IsReadError(Exception e) => e is IOException or UnauthorizedAccessException
        or SqliteException or JsonException or InvalidOperationException or ArgumentException or InvalidCastException;

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private List<RemoteThread> ReadCatalog(CancellationToken token)
    {
        var path = Path.Combine(_home, "sqlite", "codex.db");
        if (!File.Exists(path)) return [];
        using var db = OpenReadOnly(path);
        using var cmd = db.CreateCommand();
        // The catalog, unlike global project assignments, removes archived threads.
        cmd.CommandText = """
            SELECT t.host_id, t.thread_id, coalesce(t.display_title,''), coalesce(t.cwd,'')
            FROM local_thread_catalog t JOIN local_thread_catalog_hosts h ON h.host_id=t.host_id
            WHERE h.host_kind IN ('remote-control','ssh') AND t.missing_candidate=0
            ORDER BY t.source_updated_at DESC LIMIT 500
            """;
        using var rows = cmd.ExecuteReader();
        var result = new List<RemoteThread>();
        Project[]? projects = null;
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            projects ??= ReadProjectLabels();
            var host = rows.GetString(0);
            var id = rows.GetString(1);
            var cwd = rows.GetString(3).Replace('\\','/').TrimEnd('/');
            var label = projects.FirstOrDefault(p => p.Host == host &&
                (p.Path == cwd || cwd.StartsWith(p.Path + "/", StringComparison.Ordinal)))?.Label;
            label = ShortText(label ?? cwd[(cwd.LastIndexOf('/') + 1)..], 48);
            var title = ShortText(rows.GetString(2), 100);
            result.Add(new RemoteThread(host, id, label.Length > 0 ? label : "Codex",
                title));
        }
        return result;
    }

    private static string ShortText(string text, int length)
    {
        var compact = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Length > length ? compact[..(length-1)] + "…" : compact;
    }

    private Project[] ReadProjectLabels()
    {
        var path = Path.Combine(_home, ".codex-global-state.sqlite");
        if (!File.Exists(path)) return [];
        try
        {
            using var db = OpenReadOnly(path);
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE scope='global' AND key='remote-projects'";
            if (cmd.ExecuteScalar() is not string json) return [];
            using var doc = JsonDocument.Parse(json);
            var projects = new List<Project>();
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                if (p.TryGetProperty("hostId", out var h) && h.GetString() is string host &&
                    p.TryGetProperty("remotePath", out var r) && r.GetString() is string root &&
                    p.TryGetProperty("label", out var l) && l.GetString() is { Length: > 0 } label)
                    projects.Add(new Project(host, root.Replace('\\','/').TrimEnd('/'), label));
            }
            return projects.OrderByDescending(p => p.Path.Length).ToArray();
        }
        catch (Exception e) when (IsReadError(e)) { return []; }
    }

    private void ReadChanges(DateTimeOffset now, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Both the renderer and the main process write events. Include yesterday for midnight
        // rollover and a still-open log whose directory reflects the process launch date.
        foreach (var root in _logRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                var logs = new DirectoryInfo(root).EnumerateFiles("codex-desktop-*.log",
                    new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3,
                        IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Where(f => f.LastWriteTimeUtc >= (now - History).UtcDateTime || _positions.ContainsKey(f.FullName))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(12);
                foreach (var file in logs)
                {
                    token.ThrowIfCancellationRequested();
                    seen.Add(file.FullName);
                    try { ReadLog(file, now, token); }
                    catch (Exception e) when (IsReadError(e)) { /* Rotation or sharing violation. */ }
                }
            }
            catch (Exception e) when (IsReadError(e)) { }
        }
        foreach (var path in _positions.Keys.Where(k => !seen.Contains(k)).ToArray())
            _positions.Remove(path);
    }

    private void ReadLog(FileInfo file, DateTimeOffset now, CancellationToken token)
    {
        const int limit = 2 * 1024 * 1024;
        var position = _positions.GetValueOrDefault(file.FullName);
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var end = stream.Length;
        if (end == position) return;
        if (end < position) position = 0;
        var start = Math.Max(position, end - limit);
        var bytes = ArrayPool<byte>.Shared.Rent((int)(end-start));
        try
        {
            stream.Position = start;
            var block = bytes.AsSpan(0, (int)(end-start));
            stream.ReadExactly(block);
            int offset = 0;
            while (offset < block.Length)
            {
                token.ThrowIfCancellationRequested();
                int newline = block[offset..].IndexOf((byte)'\n');
                if (newline < 0) break; // Re-read a partially written line on the next refresh.
                var line = block.Slice(offset, newline);
                if ((offset != 0 || position == start) && line.Length is > 30 and < 65536
                    && (line.IndexOf("Reasoning summary item completed "u8) >= 0
                        || line.IndexOf("received turn-complete "u8) >= 0 || line.IndexOf("method=turn/start "u8) >= 0
                        || line.IndexOf("method=thread/archive "u8) >= 0 || line.IndexOf("Sending turn interrupt "u8) >= 0
                        || line.IndexOf("remote_connections.connection_state_changed "u8) >= 0))
                    Observe(Encoding.UTF8.GetString(line).TrimEnd('\r'), now);
                offset += newline + 1;
            }
            _positions[file.FullName] = start + offset;
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
    }

    // Only the timestamp, event kind and routing identifiers survive this call.
    private void Observe(string line, DateTimeOffset now)
    {
        int space = line.IndexOf(' ');
        if (space < 0 || !DateTimeOffset.TryParse(line.AsSpan(0,space), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var at) || at > now.AddSeconds(5) || now-at > History) return;
        var body = line.AsSpan(space + 1);
        if (body.StartsWith("info [electron-message-handler] remote_connections.connection_state_changed "))
        {
            if (Field(line, "hostId") is { } host && Field(line, "state") is { } state &&
                state != "connected" && at > _disconnected.GetValueOrDefault(host))
                _disconnected[host] = at;
            return;
        }
        string? id;
        Kind kind;
        if (body.StartsWith("info [host-app-server-manager] Reasoning summary item completed "))
        {
            id = Field(line, "threadId");
            kind = Kind.Progress;
        }
        else if (body.StartsWith("info [electron-message-handler] [desktop-notifications] received turn-complete "))
        {
            id = Field(line, "conversationId");
            kind = Kind.TurnEnded;
        }
        else if (body.StartsWith("info [host-app-server-manager] Sending turn interrupt "))
        {
            id = Field(line, "threadId");
            kind = Kind.Interrupted;
        }
        else if (body.StartsWith("info [AppServerConnection] response_routed "))
        {
            id = Field(line, "conversationId");
            var error = Field(line, "errorCode");
            if (error == null) return;
            switch (Field(line, "method"))
            {
                case "thread/archive" when error == "null": kind = Kind.Archived; break;
                case "turn/start": kind = error == "null" ? Kind.Started : Kind.Failed; break;
                default: return;
            }
        }
        else return;
        if (id == null || !Guid.TryParse(id, out _)) return;
        if (_events.TryGetValue(id, out var last) && (last.At > at || (last.At == at && last.Kind >= kind))) return;
        _events[id] = new Signal(kind, at);
    }

    private static string? Field(string line, string key)
    {
        int start = line.LastIndexOf(" " + key + "=", StringComparison.Ordinal);
        if (start < 0) return null;
        start += key.Length + 2;
        int end = line.IndexOf(' ', start);
        return end < 0 ? line[start..] : line[start..end];
    }
}
