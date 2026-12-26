using TaskbarQuota.AgentActivity;
using TaskbarQuota.Usage;
using static TaskbarQuota.AgentActivity.AgentActivityStatus;

namespace TaskbarQuota.Tests;

public sealed class AgentActivitySelectionTests
{
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private AgentActivityItem Job(string id, AgentActivityStatus status, int age = 0)
        => new(id, ProviderId.Codex, id, "", status, _now.AddSeconds(-age), _now);

    [Fact]
    public void StatusOrdersTheCounterAndBothNavigationDirections()
    {
        var jobs = new[] { Job("i", Idle), Job("c", Completed), Job("f", Failed),
            Job("w", Working), Job("q", Waiting, 100) };
        var snapshot = new AgentActivitySnapshot(jobs, jobs);
        Assert.Equal("q", snapshot.Primary?.Id);
        var selection = new AgentActivitySelection();
        selection.Refresh(snapshot.TrackedItems);
        Assert.False(selection.Move(-1));
        var seen = new List<string>();
        do { seen.Add(selection.Current!.Id); } while (selection.Move(1));
        Assert.Equal(["q", "w", "f", "c", "i"], seen);
        Assert.True(selection.Move(-1));
        Assert.Equal("c", selection.Current?.Id);
    }

    [Fact]
    public void FourthJobRequestingInputTakesFirstPositionAndReleasesItWhenIdle()
    {
        var jobs = new[] { Job("running", Working), Job("a", Idle, 1), Job("b", Idle, 2),
            Job("fourth", Idle, 3) with { Provider = ProviderId.Claude, RemoteProject = "demo" }, Job("d", Idle, 4) };
        var service = new AgentActivityService();
        var selection = new AgentActivitySelection();
        void Change(AgentActivityStatus status)
        {
            jobs[3] = jobs[3] with { Status = status };
            service.ApplyScan(jobs);
            selection.Refresh(service.Snapshot.TrackedItems);
        }
        Change(Idle);
        Assert.Equal("fourth", service.Snapshot.TrackedItems[3].Id);
        Assert.Equal("running", selection.Current?.Id);
        Change(Waiting);
        Assert.Equal(5, selection.Count);
        Assert.Equal(0, selection.Index);
        Assert.Equal("fourth", selection.Current?.Id);
        Assert.Equal("fourth", service.Snapshot.ItemsForDisplay(null)[0].Id);
        Change(Idle);
        Assert.Equal("running", selection.Current?.Id);
        Assert.Equal(0, selection.Index);
    }

    [Fact]
    public void ManualChoiceSurvivesRefreshUntilHigherPriorityWorkAppears()
    {
        var work = Job("working", Working);
        var idle = Job("idle", Idle);
        var selection = new AgentActivitySelection();
        selection.Refresh(new AgentActivitySnapshot([work, idle]).TrackedItems);
        Assert.True(selection.Move(1));
        selection.Refresh(new AgentActivitySnapshot([idle, work with { UpdatedAt = _now.AddSeconds(1) }]).TrackedItems);
        Assert.Equal("idle", selection.Current?.Id);
        selection.Refresh(new AgentActivitySnapshot([work with { Status = Waiting }, idle]).TrackedItems);
        Assert.Equal("working", selection.Current?.Id);
        Assert.Equal(0, selection.Index);
        selection.Refresh([]);
        Assert.Null(selection.Current);
        Assert.False(selection.Move(1));
    }

    [Fact]
    public void EqualPriorityNavigationUsesStableStartAndIdAcrossUpdates()
    {
        var left = Job("alpha", Working);
        var right = Job("beta", Working);
        var snapshot = new AgentActivitySnapshot([right, left]);
        var selection = new AgentActivitySelection();
        selection.Refresh(snapshot.TrackedItems);
        Assert.Equal("alpha", selection.Current?.Id);
        Assert.True(selection.Move(1));
        var newer = left with { UpdatedAt = _now.AddSeconds(1) };
        selection.Refresh(new AgentActivitySnapshot([newer, right]).TrackedItems);
        Assert.Equal(1, selection.Index);
        Assert.Equal("beta", selection.Current?.Id);
        selection.Refresh([newer]);
        Assert.Equal(0, selection.Index);
        Assert.Equal("alpha", selection.Current?.Id);
    }

    [Fact]
    public void ExpiredResultsCannotDisplaceIdle()
    {
        var snapshot = new AgentActivitySnapshot([Job("i", Idle),
            Job("done", Completed) with { UpdatedAt = _now.AddMinutes(-2) },
            Job("failed", Failed) with { UpdatedAt = _now.AddMinutes(-6) }]);
        Assert.Equal("i", Assert.Single(snapshot.TrackedItems).Id);
    }
}
