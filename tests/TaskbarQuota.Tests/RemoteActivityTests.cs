using Microsoft.Data.Sqlite;
using TaskbarQuota.AgentActivity;
using TaskbarQuota.Controls;
using TaskbarQuota.Taskbar;
using TaskbarQuota.Usage;
using Row = TaskbarQuota.AgentActivity.ClaudeRemoteActivityReader.SidebarRow;

namespace TaskbarQuota.Tests;

public sealed class RemoteActivityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("taskbarquota-remote-").FullName;
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private const string ThreadId = "01801234-2222-4333-8444-999999999999";
    private string LogPath => Path.Combine(_root, "codex-desktop-test.log");

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("실행 중", "입력 필요", AgentActivityStatus.Working)]
    [InlineData("Running", "Needs input", AgentActivityStatus.Working)]
    [InlineData("승인 대기 중", "작업 중", AgentActivityStatus.Waiting)]
    public void ClaudeSshUsesDesktopTitleAndCurrentLinkStatus(string state, string group, AgentActivityStatus status)
    {
        File.WriteAllText(Path.Combine(_root, "local_demo.json"),
            """{"cliSessionId":"demo","title":"Build tests","sshConfig":{"sshHost":"server"}}""");
        var index = new ClaudeDesktopSessions(_root).Read(_now);
        Row[] rows = [new(group, true), new($"Build tests {state} server · SSH")];
        var item = Assert.Single(ClaudeRemoteActivityReader.ToItems(rows, _now, sessions: index.Values));
        Assert.Equal("demo", item.ThreadId);
        Assert.Equal("Remote · Build tests", AgentActivitySummary.ActivityTitle(item));
        Assert.Equal(status, item.Status);
        Assert.Empty(ClaudeRemoteActivityReader.ToItems(rows, _now, sessions: [new("other", "Build tests", "elsewhere")]));
        Assert.Empty(ClaudeRemoteActivityReader.ToItems(rows, _now, sessions: [index["demo"], new("other", "Build tests", "server")]));
    }

    [Theory]
    [InlineData("user", "tool_result")]
    [InlineData("assistant", "thinking")]
    [InlineData("assistant", "text")]
    public void ClaudeSessionTitleAndNewerResponseWinOverAnOldQuestion(string role, string part)
    {
        var transcript = """
            {"type":"custom-title","customTitle":"Old"}
            {"type":"custom-title","customTitle":"Build tests"}
            {"type":"user","message":{"content":"a different prompt"}}
            {"type":"assistant","message":{"content":[{"type":"tool_use","name":"AskUserQuestion"}]}}
            """ + "\n" + System.Text.Json.JsonSerializer.Serialize(new { type = role, message = new { content = new[] { new { type = part, text = "new" } } } });
        var tail = AgentActivityScanner.ParseTranscriptForTesting(ProviderId.Claude, transcript);
        Assert.Equal("Build tests", tail.SessionTitle);
        Assert.NotEqual(AgentActivityScanner.TranscriptState.Waiting, tail.State);
    }

    private CodexRemoteActivityReader CreateReader()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sqlite"));
        using var db = new SqliteConnection($"Data Source={Path.Combine(_root, "sqlite", "codex.db")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE local_thread_catalog_hosts(host_id TEXT,host_kind TEXT);
            CREATE TABLE local_thread_catalog(host_id TEXT,thread_id TEXT,display_title TEXT,cwd TEXT,
                source_recency_at INTEGER,source_updated_at INTEGER,missing_candidate INTEGER);
            INSERT INTO local_thread_catalog_hosts VALUES('host1','remote-control'),('local','local');
            INSERT INTO local_thread_catalog VALUES('host1','{ThreadId}','Build tests','/home/demo/api',1,1,0),
              ('local','{ThreadId}','Local duplicate','/local',1,1,0),('host1','gone','Old','/old',1,1,1);
            """;
        command.ExecuteNonQuery();
        return new CodexRemoteActivityReader(_root, _root);
    }

    private string Event(int seconds, string body) => $"{_now.AddSeconds(seconds):O} info {body}\n";
    private const string Start = "[AppServerConnection] response_routed conversationId=" + ThreadId + " errorCode=null method=turn/start requestId=1";
    private const string Progress = "[host-app-server-manager] Reasoning summary item completed itemId=1 summary=[] threadId=" + ThreadId + " turnId=2";
    private const string End = "[electron-message-handler] [desktop-notifications] received turn-complete conversationId=" + ThreadId + " turnId=2";

    [Fact]
    public void RemoteProgressAcrossFilesUpdatesAndExpiresWithoutFalseCompletion()
    {
        var reader = CreateReader();
        File.WriteAllText(LogPath, Event(-100,Start));
        var quiet = Assert.Single(reader.Scan(_now));
        Assert.Equal(AgentActivityStatus.Idle, quiet.Status);
        Assert.Equal("Idle", AgentActivitySummary.CompactStatus(quiet, _now).Text);
        Assert.Empty(quiet.Step);
        Assert.Single(new AgentActivitySnapshot([quiet]).CompactItems);
        File.AppendAllText(LogPath,Event(-1,Progress).TrimEnd());
        Assert.Equal(quiet, Assert.Single(reader.Scan(_now)));
        File.AppendAllText(LogPath,"\n");
        var item=Assert.Single(reader.Scan(_now));
        Assert.Equal("api",item.RemoteProject);
        Assert.Equal("Build tests",item.Title);
        Assert.Equal("Remote · Build tests", AgentActivitySummary.ActivityTitle(item));
        Assert.Equal("Working", item.StatusText);
        Assert.Equal("Working", AgentActivitySummary.CompactStatus(item, _now).Text);
        Assert.Empty(item.Step);
        var service=new AgentActivityService();
        service.ApplyScan([item]);
        Assert.Equal(item.Id,service.Snapshot.Primary?.Id);
        Assert.Equal(AgentActivityStatus.Idle, Assert.Single(reader.Scan(_now.AddSeconds(29))).Status);
        Assert.Empty(reader.Scan(_now.AddMinutes(16)));
    }

    [Fact]
    public void LocalWidgetStillShowsTheCurrentStep()
    {
        var local = new AgentActivityItem("local", ProviderId.Codex, "Demo", "Thinking",
            AgentActivityStatus.Working, _now, _now);
        var (text, next) = AgentActivitySummary.CompactStatus(local with { StatusSince = _now }, _now.AddMinutes(2));
        Assert.Equal("Working · Thinking", text);
        Assert.Null(next);
        Assert.Equal("Demo", AgentActivitySummary.ActivityTitle(local));
    }

    [Theory]
    [InlineData(0, "just now", 60000)]
    [InlineData(12500, "just now", 47500)]
    [InlineData(59000, "just now", 1000)]
    [InlineData(60000, "1m", 60000)]
    [InlineData(125000, "2m", 55000)]
    [InlineData(3900000, "1h 5m", 60000)]
    public void RemoteTimerFollowsStatusSinceWithoutNewEvents(int milliseconds, string elapsed, int nextMs)
    {
        var item = new AgentActivityItem("remote", ProviderId.Codex, "Demo", "", AgentActivityStatus.Working,
            _now.AddMinutes(-10), _now) { RemoteProject = "api", StatusSince = _now };
        var (text, next) = AgentActivitySummary.CompactStatus(item, _now.AddMilliseconds(milliseconds));
        Assert.Equal($"Working · {elapsed}", text);
        Assert.Equal(item.StatusWithDuration(_now.AddMilliseconds(milliseconds)), text);
        Assert.Equal(TimeSpan.FromMilliseconds(nextMs), next);
    }

    [Fact]
    public void UntitledRemoteNeverFallsBackToTheProject()
    {
        var reader = CreateReader();
        using var db = new SqliteConnection($"Data Source={Path.Combine(_root, "sqlite", "codex.db")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE local_thread_catalog SET display_title = ''";
        command.ExecuteNonQuery();
        File.WriteAllText(LogPath, Event(-1, Start));
        var item = Assert.Single(reader.Scan(_now));
        Assert.Equal("Remote · Untitled session", AgentActivitySummary.ActivityTitle(item));
    }

    [Fact]
    public void TerminalSignalWinsAcrossRotatedLogsAndAnotherTurnCanStart()
    {
        var reader = CreateReader();
        File.WriteAllText(LogPath, Event(-3,Start) + Event(-1,End));
        File.WriteAllText(Path.Combine(_root,"codex-desktop-other.log"),Event(-2,Progress));
        var ended = Assert.Single(reader.Scan(_now));
        Assert.Equal("Response received", ended.Step);
        Assert.Equal(AgentActivityStatus.Working, ended.Status);
        Assert.Equal(AgentActivityStatus.Idle, Assert.Single(reader.Scan(_now.AddSeconds(29))).Status);
        File.AppendAllText(LogPath,Event(2,Start));
        Assert.True(Assert.Single(reader.Scan(_now.AddSeconds(3))).IsLive);
        File.AppendAllText(LogPath,Event(4,Start.Replace("turn/start","thread/archive")));
        Assert.Empty(reader.Scan(_now.AddSeconds(5)));
    }

    [Fact]
    public void ErrorInterruptAndDisconnectReleaseLiveSlot()
    {
        var reader = CreateReader();
        File.WriteAllText(LogPath, Event(-5,Start.Replace("errorCode=null","errorCode=500")));
        var failed = Assert.Single(reader.Scan(_now));
        Assert.Equal(AgentActivityStatus.Failed, failed.Status);
        Assert.Equal("Remote start failed", failed.Step);
        File.AppendAllText(LogPath,Event(-4,Progress)+Event(-3,"[host-app-server-manager] Sending turn interrupt threadId="+ThreadId));
        Assert.Empty(reader.Scan(_now));
        File.AppendAllText(LogPath,Event(-2,Start)+Event(-1,"[electron-message-handler] remote_connections.connection_state_changed hostId=host1 state=disconnected"));
        Assert.Empty(reader.Scan(_now));
    }

    [Fact]
    public void NoCatalogOrUnknownSchemaLeavesOtherProvidersAlone()
    {
        var reader = new CodexRemoteActivityReader(_root, _root);
        Assert.Empty(reader.Scan(_now));
        Directory.CreateDirectory(Path.Combine(_root,"sqlite"));
        File.WriteAllText(Path.Combine(_root,"sqlite","codex.db"),"invalid");
        Assert.Empty(reader.Scan(_now.AddSeconds(20)));
    }

    [Theory]
    [InlineData(true, false, 29, AgentActivityStatus.Working)]
    [InlineData(true, false, 30, AgentActivityStatus.Idle)]
    [InlineData(true, false, 600, AgentActivityStatus.Idle)]
    [InlineData(true, true, 600, AgentActivityStatus.Waiting)]
    [InlineData(false, true, 0, AgentActivityStatus.Completed)]
    [InlineData(false, false, 600, AgentActivityStatus.Completed)]
    public void LocalSessionUsesProcessCountBeforeTheThirtySecondClock(
        bool live, bool waiting, int seconds, AgentActivityStatus expected)
    {
        Assert.Equal(expected, AgentActivityScanner.SessionStatus(live, waiting, _now.AddSeconds(-seconds), _now));
    }

    [Fact]
    public void OneDesktopCanMoveTheOlderConversationFromIdleToCompletedAndBack()
    {
        var live = new Dictionary<ProviderId, int> { [ProviderId.Claude] = 1 };
        var last = _now.AddSeconds(-40);
        AgentActivityStatus Status(int rank)
        {
            bool claimed = AgentActivityScanner.ShouldClaimLive(ProviderId.Claude, last, rank, live, new HashSet<ProviderId>(), _now);
            return AgentActivityScanner.SessionStatus(claimed, false, last, _now);
        }
        Assert.Equal(AgentActivityStatus.Idle, Status(0));
        Assert.Equal(AgentActivityStatus.Completed, Status(1));
        live[ProviderId.Claude] = 2;
        Assert.Equal(AgentActivityStatus.Idle, Status(1));
    }

    [Theory]
    [InlineData("Demo Remote Control · 연결됨")]
    [InlineData("Demo Remote Control • Online")]
    [InlineData("Demo Remote Control · Offline")]
    [InlineData("Demo Remote Control · 오프라인")]
    [InlineData("Demo Remote Control · Connecting")]
    [InlineData("Demo Remote Control · unknown")]
    [InlineData("Remote Control · Connected")]
    [InlineData("A regular session")]
    public void NoTaskFromConnectionOrUnrelatedLinkAlone(string link)
    {
        Assert.Empty(ClaudeRemoteActivityReader.ToItems([new(link)], _now));
    }

    [Theory]
    [InlineData("작업 중", AgentActivityStatus.Working)]
    [InlineData("입력 필요", AgentActivityStatus.Waiting)]
    [InlineData("Working", AgentActivityStatus.Working)]
    [InlineData("Needs input", AgentActivityStatus.Waiting)]
    public void ClaudeFollowsKnownActivityOnly(string heading, AgentActivityStatus expected)
    {
        var item = Assert.Single(ClaudeRemoteActivityReader.ToItems([
            new(heading, true), new("Demo Remote Control · 연결됨"), new("Other Remote Control · 오프라인"),
            new("Pinned", true), new("Unrelated Remote Control · Connected")
        ], _now));
        Assert.Equal("Demo", item.Title);
        Assert.Equal(expected, item.Status);
        Assert.Equal("Remote · Demo", AgentActivitySummary.ActivityTitle(item));
        var timed = item with { StatusSince = _now.AddMinutes(-2) };
        Assert.Equal($"{item.StatusText} · 2m", AgentActivitySummary.CompactStatus(timed, _now).Text);
        Assert.Equal(expected == AgentActivityStatus.Waiting ? "Input needed" : string.Empty, item.Step);
        Assert.DoesNotContain("Demo", item.Id);
    }

    [Theory]
    [InlineData("승인 대기 중")]
    [InlineData("Waiting for approval")]
    public void ApprovalRequestIsExplainedOnlyInTheFlyout(string state)
    {
        var item = Assert.Single(ClaudeRemoteActivityReader.ToItems([new($"Demo Remote Control · {state}")], _now));
        Assert.Equal("Waiting", AgentActivitySummary.CompactStatus(item, _now).Text);
        Assert.Equal("Approval needed", item.Step);
    }

    [Theory]
    [InlineData("유휴")]
    [InlineData("Idle")]
    [InlineData("검토 준비 완료")]
    [InlineData("Ready for review")]
    public void ClaudeOnlyTimesIdleAfterObservingActivity(string heading)
    {
        var group = new Row(heading, true);
        var link = new Row("Demo Remote Control · Connected");
        var service = new AgentActivityService();
        Assert.Empty(ClaudeRemoteActivityReader.ToItems([group, link], _now));
        var working = ClaudeRemoteActivityReader.ToItems([new("Working", true), link], _now);
        service.ApplyScan(working);
        Assert.Equal(AgentActivityStatus.Working, service.Snapshot.Primary?.Status);
        var recent = ClaudeRemoteActivityReader.ToItems([group, link], _now.AddSeconds(29), working);
        Assert.Equal(AgentActivityStatus.Working, Assert.Single(recent).Status);
        service.ApplyScan(recent);
        var current = Assert.Single(service.Snapshot.CompactItems);
        Assert.Equal(_now, current.UpdatedAt);
        Assert.Equal("Working · just now", AgentActivitySummary.CompactStatus(current, current.StatusSince!.Value.AddSeconds(29)).Text);
        Assert.Empty(recent[0].Step);
        var idle = ClaudeRemoteActivityReader.ToItems([group, link], _now.AddSeconds(30), recent);
        service.ApplyScan(idle);
        Assert.Equal(AgentActivityStatus.Idle, service.Snapshot.Primary?.Status);
        Assert.Equal("Idle · just now", AgentActivitySummary.CompactStatus(service.Snapshot.Primary!, _now.AddSeconds(30)).Text);
        Assert.Empty(Assert.Single(idle).Step);
        Assert.Equal(_now, service.Snapshot.Primary?.UpdatedAt);
        Assert.False(service.Snapshot.HasUnreadCompletions);
        service.Dismiss(idle[0].Id);
        var repeat = ClaudeRemoteActivityReader.ToItems([group, link], _now.AddMinutes(10), idle);
        service.ApplyScan(repeat);
        Assert.Empty(service.Snapshot.Items);
        Assert.Empty(ClaudeRemoteActivityReader.ToItems([group, link], _now.AddMinutes(16), repeat));
        var waiting = ClaudeRemoteActivityReader.ToItems([new("입력 필요", true), link], _now.AddMinutes(11), repeat);
        service.ApplyScan(waiting);
        Assert.Equal(AgentActivityStatus.Waiting, service.Snapshot.Primary?.Status);
        Assert.Empty(ClaudeRemoteActivityReader.ToItems(
            [new("Demo Remote Control · Offline")], _now.AddMinutes(12), waiting));
    }

    [Fact]
    public void ClaudeUsesLocalTimingWhenQuietAndDropsAnUnclassifiedConnection()
    {
        var link = new Row("Demo Remote Control · Connected");
        var working = ClaudeRemoteActivityReader.ToItems([new("Working", true), link], _now);
        Assert.Equal(AgentActivityStatus.Working, Assert.Single(working).Status);
        Assert.Empty(ClaudeRemoteActivityReader.ToItems([link], _now.AddSeconds(4), working));
        var previous = working;
        foreach (var seconds in new[] { 4, 29, 30, 60 })
        {
            var now = _now.AddSeconds(seconds);
            previous = ClaudeRemoteActivityReader.ToItems([new("Working", true), link with { ItemStatus = "Idle" }],
                now, previous);
            var local = AgentActivityScanner.SessionStatus(true, false, _now, now);
            Assert.Equal(local, Assert.Single(previous).Status);
        }
    }

    [Fact]
    public void ClaudePerItemStateOverridesSectionsAndIdenticalTitlesRemainDistinct()
    {
        var items = ClaudeRemoteActivityReader.ToItems([
            new("Working", true), new("A Remote Control · Connected"),
            new("A Remote Control · Connected", ItemStatus: "Needs input"),
            new("B Remote Control · Connected", ItemStatus: "Idle"),
            new("C Remote Control · 입력 대기 중")
        ], _now);
        Assert.Equal(3, items.Length);
        Assert.Equal(3, items.Select(x => x.Id).Distinct().Count());
        Assert.Equal(2, items.Count(x => x.Status == AgentActivityStatus.Waiting));
    }

    [Fact]
    public async Task DisablingClaudeRemovesVisibleSessionsAndStopsReading()
    {
        int calls = 0;
        var reader = new ClaudeRemoteActivityReader(_ =>
        {
            Interlocked.Increment(ref calls);
            return [new("작업 중", true), new("App Remote Control · 연결됨")];
        });
        Assert.Empty(reader.Scan(_now, false, default));
        Assert.Equal(0, calls);
        var rows = reader.Scan(_now, true, default);
        for (int i = 0; i < 100 && rows.Length == 0; i++)
        {
            await Task.Delay(10);
            rows = reader.Scan(_now, true, default);
        }
        Assert.Single(rows);
        Assert.Empty(reader.Scan(_now.AddSeconds(10), false, default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SuspendedClaudeDoesNotLeaveAWorkingCardOrQueueMoreReads()
    {
        int calls = 0;
        using var pending = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var reader = new ClaudeRemoteActivityReader(_ =>
        {
            if (Interlocked.Increment(ref calls) == 2)
            {
                pending.Set();
                resume.Wait(TimeSpan.FromSeconds(5));
            }
            return [new("Working", true), new("Demo Remote Control · Connected")];
        });
        try
        {
            var rows = reader.Scan(_now, true, default);
            for (int i = 0; i < 100 && rows.Length == 0; i++)
            {
                await Task.Delay(10);
                rows = reader.Scan(_now, true, default);
            }
            Assert.Equal(AgentActivityStatus.Working, Assert.Single(rows).Status);
            Assert.Single(reader.Scan(_now.AddSeconds(4), true, default));
            Assert.True(pending.Wait(TimeSpan.FromSeconds(2)));
            Assert.Empty(reader.Scan(_now.AddSeconds(21), true, default));
            Assert.Empty(reader.Scan(_now.AddSeconds(22), false, default));
            Assert.Empty(reader.Scan(_now.AddSeconds(23), true, default));
            Assert.Equal(2, calls);
        }
        finally
        {
            resume.Set();
        }
    }

    [Fact]
    public async Task DesktopScanMatchesExpectedActivityWhenConfigured()
    {
        // Validate the real sidebar separately from the task filter, without logging titles.
        if (!int.TryParse(Environment.GetEnvironmentVariable("TQ_EXPECT_REMOTE_LINKS"), out int links)
            || !int.TryParse(Environment.GetEnvironmentVariable("TQ_EXPECT_ACTIVE"), out int active))
            return;
        var rows = await Task.Run(() => ClaudeRemoteActivityReader.ReadSidebar(default));
        Assert.Equal(links, rows.Count(i => !i.IsHeading));
        var items = ClaudeRemoteActivityReader.ToItems(rows, _now);
        var service = new AgentActivityService();
        service.ApplyScan(items);
        Assert.Equal(active, service.Snapshot.Items.Count);
        Assert.Equal(active, TaskBarManager.VisibleWidgetActivity(service.Snapshot).CompactItems.Count);
    }

    [Theory]
    [InlineData(TaskbarPlacementMode.QuotaPrimary,true)]
    [InlineData(TaskbarPlacementMode.TasksPrimary,false)]
    public void SplitRoutesBothSnapshotsAndFallsBackWhenUnplugged(TaskbarPlacementMode mode,bool primaryQuota)
    {
        var item=new AgentActivityItem("remote",ProviderId.Codex,"Build","Test",AgentActivityStatus.Working,_now,_now);
        var snapshot=new AgentActivitySnapshot([item],[item]);
        HashSet<string> displays=["DISPLAY2","DISPLAY1"];
        bool Quota(string display)=>TaskbarContentRouter.IsRoutedToDisplay(ProviderId.Codex,mode,"",display,
            "DISPLAY2",displays,_=>null,_=>true,_=>WidgetSettingsService.AllDisplaysPinDestination);
        AgentActivitySnapshot Activity(string display)=>TaskbarContentRouter.ActivityForDisplay(snapshot,mode,"",display,
            "DISPLAY2",displays,_=>null,_=>true,_=>WidgetSettingsService.AllDisplaysPinDestination);
        Assert.Equal(primaryQuota,Quota("DISPLAY2"));
        Assert.Equal(!primaryQuota,Quota("DISPLAY1"));
        Assert.Equal(!primaryQuota,Activity("DISPLAY2").Primary!=null);
        Assert.Equal(primaryQuota,Activity("DISPLAY1").Primary!=null);
        displays.Remove("DISPLAY1");
        Assert.True(Quota("DISPLAY2"));
        Assert.Same(item,Activity("DISPLAY2").Primary);
    }

    [Fact]
    public void TaskOnlyScreenDoesNotReserveRoomForInvisibleQuota()
    {
        var placement=TaskbarWidgetPlacement.PlaceActivityBesideQuota(0,0,int.MinValue,1,
            TaskbarWidgetOrder.QuotaFirst,[(40,175)]);
        Assert.Equal(40,placement?.ActivityX);
        Assert.Equal(135,placement?.ActivityWidth);
    }
}
