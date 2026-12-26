using TaskbarQuota.Usage;
using TaskbarQuota.Taskbar;

namespace TaskbarQuota.Tests;

[Collection(WidgetRowSettingsCollection.Name)]
public class TaskbarPlacementSettingsTests
{
    [Fact]
    public void LeftLockStartsEnabledAndCanBeTurnedOffWithoutDeletingManualPositions()
    {
        bool previous = WidgetSettingsService.LockTaskbarLeft;
        var temp = Directory.CreateTempSubdirectory("taskbarquota-lock-");
        using var storage = AppStorage.OverrideAppDataDirectoryForTesting(temp.FullName);
        try
        {
            var saved = Path.Combine(temp.FullName, "taskbar-widget-position.txt");
            File.WriteAllText(saved, "353");
            Assert.True(WidgetSettingsService.LoadLockTaskbarLeft());
            WidgetSettingsService.ApplyLockTaskbarLeft(true);
            WidgetSettingsService.ApplyLockTaskbarLeft(false);
            Assert.False(WidgetSettingsService.LoadLockTaskbarLeft());
            WidgetSettingsService.ApplyLockTaskbarLeft(true);
            Assert.True(WidgetSettingsService.LoadLockTaskbarLeft());
            Assert.Equal("353", File.ReadAllText(saved));
        }
        finally
        {
            WidgetSettingsService.ApplyLockTaskbarLeft(previous);
            temp.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(150, 1.25)]
    [InlineData(212, 1.5)]
    public void LeftLockAnchorsActivityAndQuotaEvenWhenWidthsChange(int anchor, double scale)
    {
        var gaps = TaskbarWidgetPlacement.LeftLane([(0, 720), (1220, 1840)], anchor, 960, scale, true);
        Assert.Single(gaps);
        foreach (var width in new[] {0, 94, 204, 284})
        {
            var pair = TaskbarWidgetPlacement.PlaceActivityBesideQuota(anchor, width, int.MinValue,
                scale, TaskbarWidgetOrder.QuotaFirst, gaps);
            Assert.Equal(anchor, pair?.QuotaX);
            if (width == 0) Assert.Equal(anchor, pair?.ActivityX);
        }
    }

    [Fact]
    public void LeftLockSkipsButtonPaddingAndNeverJumpsAcrossTheCenteredDock()
    {
        var gaps = TaskbarWidgetPlacement.LeftLane([(0, 8), (164, 292), (1248, 1880)], 0, 950, 1, true);
        Assert.Equal((164, 292), Assert.Single(gaps));
        Assert.Null(TaskBarWidget.PlaceInFittingGap(164, gaps, 160));
        Assert.Empty(TaskbarWidgetPlacement.LeftLane([(0, 32), (1150, 1860)], 0, 950, 1, true));
        Assert.Equal((1100, 1880), Assert.Single(
            TaskbarWidgetPlacement.LeftLane([(1100, 1880)], 0, 950, 1, false)));
    }

    [Fact]
    public void Placement_and_adaptive_assignments_round_trip()
    {
        var previousMode = WidgetSettingsService.CurrentTaskbarPlacement;
        var previousSelection = WidgetSettingsService.SelectedTaskbarDisplayKey;
        var previousAssignments = Enum.GetValues<ProviderId>()
            .Select(provider => (Provider: provider.ToString(), Display: WidgetSettingsService.GetAdaptiveProviderDisplay(provider)))
            .Where(pair => pair.Display is not null)
            .ToDictionary(pair => pair.Provider, pair => pair.Display!);
        var previousPinAssignments = Enum.GetValues<ProviderId>()
            .Select(provider => (Provider: provider.ToString(), Display: WidgetSettingsService.GetPinnedProviderDisplay(provider)))
            .Where(pair => pair.Display is not null)
            .ToDictionary(pair => pair.Provider, pair => pair.Display!);
        string directory = Path.Combine(Path.GetTempPath(), "taskbarquota-placement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var storageOverride = AppStorage.OverrideAppDataDirectoryForTesting(directory);
            WidgetSettingsService.ReloadTaskbarPlacementForTesting();
            Assert.Equal(TaskbarPlacementMode.QuotaPrimary, WidgetSettingsService.CurrentTaskbarPlacement);
            WidgetSettingsService.ApplyTaskbarPlacement(TaskbarPlacementMode.TasksPrimary);
            WidgetSettingsService.ReloadTaskbarPlacementForTesting();
            Assert.Equal(TaskbarPlacementMode.TasksPrimary, WidgetSettingsService.CurrentTaskbarPlacement);

            WidgetSettingsService.ApplyTaskbarPlacement(TaskbarPlacementMode.SelectedDisplay, "DISPLAY2");
            Assert.True(WidgetSettingsService.SetAdaptiveProviderDisplay(ProviderId.Codex, "DISPLAY1"));
            WidgetSettingsService.SetPinnedProviderDisplay(ProviderId.Codex, "DISPLAY2");
            Assert.Equal("1", File.ReadAllText(Path.Combine(directory, "taskbar-placement-mode.txt")));

            WidgetSettingsService.ReloadTaskbarPlacementForTesting();
            Assert.Equal(TaskbarPlacementMode.SelectedDisplay, WidgetSettingsService.CurrentTaskbarPlacement);
            Assert.Equal("DISPLAY2", WidgetSettingsService.SelectedTaskbarDisplayKey);
            Assert.Equal("DISPLAY1", WidgetSettingsService.GetAdaptiveProviderDisplay(ProviderId.Codex));
            Assert.Equal("DISPLAY2", WidgetSettingsService.GetPinnedProviderDisplay(ProviderId.Codex));
        }
        finally
        {
            WidgetSettingsService.RestoreTaskbarPlacementForTesting(
                previousMode,
                previousSelection,
                previousAssignments,
                previousPinAssignments);
            Directory.Delete(directory, recursive: true);
        }
    }
}
