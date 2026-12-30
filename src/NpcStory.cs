using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// The game's own list of who is around at which point of an area's story (the Story table): each area has a number that
// your quests move on, and each NPC listed there is only out between two values of it.
public partial class MapSidebarWindow
{
    private ILookup<uint, (uint Story, int Begin, int End)>? storyNpcs;
    private readonly Dictionary<uint, int> storyNow = new();

    private ILookup<uint, (uint Story, int Begin, int End)> StoryNpcs() => storyNpcs ??= dataManager.GetExcelSheet<Story>()
        .SelectMany(row => row.StoryListener.Select(l => (Npc: l.Listener.RowId, Entry: (Story: row.RowId, Begin: (int)l.SequenceBegin, End: (int)l.SequenceEnd))))
        .Where(x => x.Npc is >= 1000000 and < 2000000)
        .ToLookup(x => x.Npc, x => x.Entry);

    // Where an area's story stands for you: the furthest step whose quests you've done or are far enough into.
    private unsafe int StoryAt(uint story)
    {
        if (storyNow.TryGetValue(story, out var known))
            return known;

        var manager = QuestManager.Instance();
        var at = 0;
        if (manager != null && dataManager.GetExcelSheet<Story>().GetRowOrDefault(story) is { } row)
        {
            foreach (var step in row.StoryDefine)
            {
                var done = step.CompletedQuest.Select(q => q.RowId).Where(q => q != 0).ToList();
                var on = step.AcceptedQuest
                    .Select((q, i) => (Quest: q.RowId, Need: i < step.AcceptedQuestSequence.Count ? (int)step.AcceptedQuestSequence[i] : 0))
                    .Where(x => x.Quest != 0).ToList();
                if (done.Count == 0 && on.Count == 0)
                    continue;

                bool Done(uint q) => QuestManager.IsQuestComplete(q);
                bool On((uint Quest, int Need) x) => manager->IsQuestAccepted((ushort)(x.Quest & 0xFFFF))
                    && QuestManager.GetQuestSequence((ushort)(x.Quest & 0xFFFF)) >= x.Need;
                if ((done.Count == 0 || (step.CompletedQuestOperator == 1 ? done.All(Done) : done.Any(Done)))
                    && (on.Count == 0 || (step.AcceptedQuestOperator == 1 ? on.All(On) : on.Any(On)))
                    && step.Sequence > at)
                    at = (int)step.Sequence;
            }
        }

        return storyNow[story] = at;
    }

    // Null for someone the story doesn't move about.
    private bool? InStory(uint npc)
    {
        var entries = StoryNpcs()[npc].ToList();
        return entries.Count == 0 ? null : entries.Any(e => StoryAt(e.Story) is var at && at >= e.Begin && at < e.End);
    }
}
