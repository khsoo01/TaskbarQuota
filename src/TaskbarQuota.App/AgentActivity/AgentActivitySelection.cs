using System.Collections.Generic;
using System.Linq;

namespace TaskbarQuota.AgentActivity;

/// <summary>Selection for one taskbar or floating widget, independent of other displays.</summary>
internal sealed class AgentActivitySelection
{
    private IReadOnlyList<AgentActivityItem> _items = [];
    private bool _manual;

    internal int Index { get; private set; } = -1;
    internal int Count => _items.Count;
    internal AgentActivityItem? Current => Index >= 0 ? _items[Index] : null;

    internal void Refresh(IReadOnlyList<AgentActivityItem> ordered)
    {
        var previous = Current;
        int index = -1;
        if (previous != null)
        {
            for (int i = 0; i < ordered.Count; i++)
                if (ordered[i].Id == previous.Id)
                {
                    index = i;
                    break;
                }
        }

        if (index < 0 || ordered[index].Status != previous!.Status)
            _manual = false;

        // Do not undo an arrow/wheel selection on a timer tick. A new higher
        // priority job, including an existing job requesting input, can interrupt it.
        if (_manual && ordered.Any(item => item.DisplayPriority > ordered[index].DisplayPriority
            && !_items.Any(old => old.Id == item.Id && old.DisplayPriority >= item.DisplayPriority)))
            _manual = false;

        if (index < 0 || (!_manual && ordered[index].DisplayPriority < ordered[0].DisplayPriority))
            index = ordered.Count == 0 ? -1 : 0;

        _items = ordered;
        Index = index;
    }

    internal bool Move(int direction)
    {
        int next = Index + direction;
        if (Index < 0 || next < 0 || next >= Count) return false;
        Index = next;
        _manual = true;
        return true;
    }
}
