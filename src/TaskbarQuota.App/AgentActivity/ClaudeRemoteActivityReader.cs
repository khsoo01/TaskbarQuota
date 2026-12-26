using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using global::Interop.UIAutomationClient;
using TaskbarQuota.ActiveApp;
using TaskbarQuota.Interop;
using TaskbarQuota.Usage;
using TaskbarQuota.Localization;

namespace TaskbarQuota.AgentActivity;

/// <summary>
/// Reads Remote Control links and the adjacent status headings in the Claude Code sidebar.
/// The only input is a read-only accessibility snapshot. No prompts, cookies, session URLs,
/// account credentials, or server connection are needed.
/// </summary>
internal sealed class ClaudeRemoteActivityReader
{
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(15);
    private static volatile Func<string> _status = static () => Loc.Get("Custom_OpenCode");
    internal static string Status => _status();

    // Retain only counts, never titles. Resolve the language when settings reads them.
    private static Func<string> Summary(AgentActivityItem[] items)
    {
        if (items.Length == 0) return static () => Loc.Get("Custom_Empty");
        var counts = items.GroupBy(i => i.Status).Select(g => (g.Key, Count: g.Count())).ToArray();
        return () => string.Join(" · ", counts.Select(g => Loc.Format("Custom_Count",
            g.Count, AgentActivityItem.StatusLabel(g.Key).ToLowerInvariant())));
    }

    private static readonly Regex Label = new(
        @"\A(?<title>.+)\s+Remote Control\s*[·•]\s*(?<state>연결됨|연결됨 상태|온라인|오프라인|연결 끊김|연결 해제됨|연결 중|유휴|검토 준비 완료|입력 필요|작업 중|실행 중|입력 대기 중|승인 대기 중|Connected|Online|Offline|Disconnected|Connecting|Working|Running|Waiting for input|Needs input|Ready for review|Waiting for approval|Permission required|Idle)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    internal readonly record struct SidebarRow(string Name, bool IsHeading = false, string? ItemStatus = null);

    private readonly Func<CancellationToken, SidebarRow[]> _read;
    private Task<SidebarRow[]>? _pending;
    private bool _discardPending;
    private DateTimeOffset _requestedAt;
    private DateTimeOffset _nextPoll;
    private AgentActivityItem[] _items = [];

    public ClaudeRemoteActivityReader() : this(ReadSidebar) { }
    internal ClaudeRemoteActivityReader(Func<CancellationToken, SidebarRow[]> read) => _read = read;

    internal AgentActivityItem[] Scan(DateTimeOffset now, bool enabled, CancellationToken token,
        IEnumerable<ClaudeDesktopSession>? sessions = null)
    {
        if (!enabled || token.IsCancellationRequested)
        {
            _items = [];
            _discardPending = _pending != null;
            _nextPoll = default;
            _status = static () => Loc.Get("Custom_OpenCode");
            return [];
        }

        // UIA providers can stall when a desktop app is suspended. Never queue more
        // reads behind a blocked provider or hold up the other activity scanners.
        if (_pending is { IsCompleted: true } ready)
        {
            _pending = null;
            if (_discardPending)
            {
                _ = ready.Exception;
                _discardPending = false;
            }
            else if (!ready.IsCompletedSuccessfully || now - _requestedAt > Expiry)
            {
                _ = ready.Exception;
                _items = [];
                _status = static () => Loc.Get("Custom_Unreadable");
            }
            else
            {
                _items = ToItems(ready.Result, now, _items, sessions);
                _status = Summary(_items);
            }
        }
        else if (_pending != null && now - _requestedAt > Expiry)
        {
            _items = [];
            _status = static () => Loc.Get("Custom_Waiting");
        }
        if (_pending == null && now >= _nextPoll)
        {
            _requestedAt = now;
            _nextPoll = now + Refresh;
            _pending = Task.Run(() => _read(token), token);
        }
        return _items;
    }

    // "Ready for review" can be an older unread response. Do not fire a completion
    // notification just because a session came into view.
    private static AgentActivityStatus? GroupStatus(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "작업 중" or "working" => AgentActivityStatus.Working,
        "입력 필요" or "needs input" => AgentActivityStatus.Waiting,
        "검토 준비 완료" or "ready for review" => AgentActivityStatus.Idle,
        "유휴" or "idle" => AgentActivityStatus.Idle,
        _ => null
    };

    internal static AgentActivityItem[] ToItems(IEnumerable<SidebarRow> rows, DateTimeOffset now,
        IReadOnlyList<AgentActivityItem>? previous = null, IEnumerable<ClaudeDesktopSession>? sessions = null)
    {
        var prior = previous?.ToDictionary(i => i.Id);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<AgentActivityItem>();
        AgentActivityStatus? group = null;
        foreach (var row in rows)
        {
            if (row.IsHeading)
            {
                // Every section boundary matters, including custom sections and folders.
                group = GroupStatus(row.Name);
                continue;
            }
            var raw = row.Name;
            if (raw.Length > 2048) continue;
            string line = string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            string name, state, id;
            string? sshId = null;
            if (line.EndsWith("· SSH", StringComparison.OrdinalIgnoreCase) && sessions != null)
            {
                var label = line[..^5].TrimEnd();
                var matches = sessions.Where(s => !string.IsNullOrEmpty(s.SshHost)
                    && label.StartsWith(s.Title + " ", StringComparison.Ordinal)
                    && label.EndsWith(" " + s.SshHost, StringComparison.OrdinalIgnoreCase)
                    && label.Length > s.Title.Length + s.SshHost.Length).Take(2).ToArray();
                if (matches.Length != 1) continue;
                var session = matches[0];
                name = session.Title;
                state = label[name.Length..^session.SshHost!.Length].Trim().ToLowerInvariant();
                sshId = session.Id;
                id = $"claude-ssh:{sshId}";
            }
            else
            {
                var match = Label.Match(line);
                if (!match.Success) continue;
                name = match.Groups["title"].Value;
                state = match.Groups["state"].Value.ToLowerInvariant();
                int ordinal = occurrences.GetValueOrDefault(name);
                occurrences[name] = ordinal + 1;
                string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)), 0, 12);
                id = $"claude-remote:{digest}:{ordinal}";
            }
            AgentActivityStatus? observed = state switch
            {
                "연결 중" or "connecting" or "오프라인" or "연결 끊김" or "연결 해제됨"
                    or "offline" or "disconnected" => null,
                "실행 중" or "running" => AgentActivityStatus.Working,
                "승인 대기 중" or "waiting for approval" or "permission required"
                    or "입력 대기 중" or "waiting for input" => AgentActivityStatus.Waiting,
                _ => GroupStatus(state) ?? GroupStatus(row.ItemStatus) ?? group
            };
            var priorItem = prior?.GetValueOrDefault(id);
            // A connection carries no activity time. Do not start a 15-minute
            // idle timer for old sidebar entries when opening Claude Desktop.
            if (observed == null || (observed == AgentActivityStatus.Idle && priorItem == null))
                continue;
            var last = observed == AgentActivityStatus.Idle ? priorItem!.UpdatedAt : now;
            if (now - last > AgentActivityService.IdleRetention) continue;
            // As with local transcripts, a quiet session still counts as working
            // for the remainder of the activity window after the last signal.
            var status = AgentActivityScanner.SessionStatus(true, observed == AgentActivityStatus.Waiting, last, now);
            var step = status switch
            {
                AgentActivityStatus.Waiting when state is "승인 대기 중" or "waiting for approval" or "permission required"
                    => Loc.Get("Custom_Approval"),
                AgentActivityStatus.Waiting => Loc.Get("Custom_Input"),
                _ => string.Empty
            };
            result.Add(new AgentActivityItem(id, ProviderId.Claude, name, step, status,
                priorItem?.StartedAt ?? now, last, ThreadId: sshId) { RemoteProject = name });
        }
        return result.OrderByDescending(i => i.IsLive).Take(30).ToArray();
    }

    internal static SidebarRow[] ReadSidebar(CancellationToken token)
    {
        var pids = ProcessSnapshot.Capture()
            .Where(e => e.ExeName.Equals("Claude.exe", StringComparison.OrdinalIgnoreCase))
            .Select(e => (uint)e.Pid).ToHashSet();
        if (pids.Count == 0) return [];

        var windows = new List<IntPtr>();
        User32.EnumWindows((hwnd, _) =>
        {
            User32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pids.Contains(pid)) return true;
            // Closing Claude to the tray can hide the Electron window while keeping
            // its Code sidebar loaded. Query it in place, without activating the app.
            var className = new StringBuilder(128);
            User32.GetClassName(hwnd, className, className.Capacity);
            if (User32.IsWindowVisible(hwnd) || className.ToString() == "Chrome_WidgetWin_1")
                windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        if (windows.Count == 0) return [];

        using var scope = new ComScope();
        IUIAutomation ui = scope.Track<IUIAutomation>(new CUIAutomation());
        var sidebar = scope.Track(ui.CreateOrCondition(
            scope.Track(ui.CreatePropertyCondition(UIA_PropertyIds.UIA_NamePropertyId, "Sidebar")),
            scope.Track(ui.CreatePropertyCondition(UIA_PropertyIds.UIA_NamePropertyId, "사이드바"))));
        IUIAutomationCondition Type(int id) => scope.Track(
            ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, id));
        var rows = scope.Track(ui.CreateOrCondition(Type(UIA_ControlTypeIds.UIA_HyperlinkControlTypeId),
            scope.Track(ui.CreateOrCondition(Type(UIA_ControlTypeIds.UIA_TextControlTypeId),
                Type(UIA_ControlTypeIds.UIA_ButtonControlTypeId)))));
        var cache = scope.Track(ui.CreateCacheRequest());
        cache.TreeScope = TreeScope.TreeScope_Element;
        cache.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
        cache.AddProperty(UIA_PropertyIds.UIA_NamePropertyId);
        cache.AddProperty(UIA_PropertyIds.UIA_ControlTypePropertyId);
        cache.AddProperty(UIA_PropertyIds.UIA_AriaRolePropertyId);
        cache.AddProperty(UIA_PropertyIds.UIA_LocalizedControlTypePropertyId);
        cache.AddProperty(UIA_PropertyIds.UIA_ItemStatusPropertyId);

        // Same account can be visible in several windows. Use a single complete
        // sidebar, preferring the one with the largest number of remote entries.
        SidebarRow[] best = [];
        int bestCount = 0;
        foreach (var hwnd in windows.Take(8))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var window = new ComScope();
                var root = window.Track(ui.ElementFromHandle(hwnd));
                if (root == null) continue;
                var groups = window.Track(root.FindAll(TreeScope.TreeScope_Descendants, sidebar));
                for (int i = 0; groups != null && i < Math.Min(groups.Length, 8); i++)
                {
                    token.ThrowIfCancellationRequested();
                    using var group = new ComScope();
                    var panel = group.Track(groups.GetElement(i));
                    if (panel == null || panel.CurrentControlType != UIA_ControlTypeIds.UIA_GroupControlTypeId)
                        continue;
                    var elements = group.Track(panel.FindAllBuildCache(TreeScope.TreeScope_Descendants, rows, cache));
                    if (elements == null) continue;
                    var names = new List<SidebarRow>();
                    int links = 0;
                    int count = Math.Min(elements.Length, 500);
                    for (int k = 0; k < count; k++)
                    {
                        var el = group.Track(elements.GetElement(k));
                        if (el?.CachedName is not { } name) continue;
                        switch (el.CachedControlType)
                        {
                            case UIA_ControlTypeIds.UIA_TextControlTypeId
                                when el.CachedAriaRole == "heading" || el.CachedLocalizedControlType is "제목" or "heading":
                                names.Add(new SidebarRow(name, IsHeading: true));
                                break;
                            case UIA_ControlTypeIds.UIA_ButtonControlTypeId
                                when name.EndsWith("에 새 세션", StringComparison.Ordinal)
                                    || name.StartsWith("New session in ", StringComparison.OrdinalIgnoreCase):
                                // A folder could be named "Working". Its new-session button is a boundary.
                                names.Add(new SidebarRow("", IsHeading: true));
                                break;
                            case UIA_ControlTypeIds.UIA_HyperlinkControlTypeId
                                when name.Contains("Remote Control", StringComparison.OrdinalIgnoreCase)
                                    || name.EndsWith("· SSH", StringComparison.OrdinalIgnoreCase):
                                names.Add(new SidebarRow(name, ItemStatus: el.CachedItemStatus));
                                links++;
                                break;
                        }
                    }
                    if (links > bestCount)
                    {
                        best = names.ToArray();
                        bestCount = links;
                    }
                }
            }
            catch (COMException) { /* A window may be closing or navigating. */ }
        }
        return best;
    }

    private sealed class ComScope : IDisposable
    {
        private readonly List<object> _objects = new();
        public T Track<T>(T obj) where T : class
        {
            if (obj != null) _objects.Add(obj);
            return obj!;
        }
        public void Dispose()
        {
            for (int i = _objects.Count - 1; i >= 0; --i)
                if (Marshal.IsComObject(_objects[i])) Marshal.ReleaseComObject(_objects[i]);
        }
    }
}
