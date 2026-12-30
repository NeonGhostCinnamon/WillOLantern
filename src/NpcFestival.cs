using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Seasonal event NPCs sit in map layers tagged with a festival, and are only loaded while that festival runs.
public partial class MapSidebarWindow
{
    // Per zone: the NPCs placed only in festival layers, with which festivals, those placed in a normal layer, and
    // whether every file that places NPCs was read (without that, one missing from them means nothing).
    private readonly Dictionary<uint, Task<(Dictionary<uint, HashSet<ushort>> Seasonal, HashSet<uint> Ordinary, bool Whole, Dictionary<uint, System.Numerics.Vector3> At)>> festivalNpcs = new();

    private (Dictionary<uint, HashSet<ushort>> Seasonal, HashSet<uint> Ordinary, bool Whole, Dictionary<uint, System.Numerics.Vector3> At) ReadFestivalNpcs(uint zone)
    {
        var found = new Dictionary<uint, HashSet<ushort>>();
        var always = new HashSet<uint>();
        var spots = new Dictionary<uint, System.Numerics.Vector3>();
        var bg = dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone)?.Bg.ExtractText();
        if (string.IsNullOrEmpty(bg))
            return (found, always, false, spots);

        var whole = true;
        var folder = bg[..bg.LastIndexOf('/')];
        foreach (var file in new[] { "planevent", "planner", "planmap", "planlive", "bg" })
        {
            try
            {
                if (dataManager.GetFile<LgbFile>($"bg/{folder}/{file}.lgb") is not { } lgb)
                    continue;

                foreach (var layer in lgb.Layers)
                foreach (var thing in layer.InstanceObjects)
                {
                    if (thing.Object is not LayerCommon.ENPCInstanceObject npc)
                        continue;

                    var id = npc.ParentData.ParentData.BaseId;
                    if (layer.FestivalID == 0)
                    {
                        var spot = thing.Transform.Translation;
                        always.Add(id);
                        spots.TryAdd(id, new System.Numerics.Vector3(spot.X, spot.Y, spot.Z));
                    }
                    else if (found.TryGetValue(id, out var festivals))
                        festivals.Add(layer.FestivalID);
                    else
                        found[id] = new HashSet<ushort> { layer.FestivalID };
                }
            }
            catch (Exception ex)
            {
                // Some of these files don't parse; the NPCs in them are just left alone. The planner files that don't
                // were checked and hold no NPCs.
                whole &= file == "planner";
                log.Debug(ex, "[Lists] Couldn't read {0}/{1}.lgb.", folder, file);
            }
        }

        foreach (var id in always)
            found.Remove(id);
        return (found, always, whole && (found.Count > 0 || always.Count > 0), spots);
    }

    // The event, or 0, behind each quest every NPC has a part in.
    private ILookup<uint, ushort>? questEvents;

    private ILookup<uint, ushort> QuestEvents() => questEvents ??= dataManager.GetExcelSheet<Quest>()
        .Where(q => q.RowId > 65536)
        .SelectMany(q => q.QuestListenerParams.Select(p => p.Listener)
            .Concat(q.QuestParams.Where(p => p.ScriptInstruction.ExtractText().StartsWith("ACTOR", StringComparison.Ordinal)).Select(p => p.ScriptArg))
            .Append(q.IssuerStart.RowId).Append(q.TargetEnd.RowId)
            .Distinct()
            .Select(npc => (Npc: npc, Event: (ushort)q.Festival.RowId)))
        .Where(x => x.Npc is >= 1000000 and < 2000000)
        .ToLookup(x => x.Npc, x => x.Event);

    // Event NPCs the map files don't tag: all their quests belong to events, or their talk is named for one. Anyone with
    // a shop or another job is left alone.
    private bool EventOnly(uint npc, out List<ushort> events)
    {
        events = QuestEvents()[npc].ToList();
        if (dataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc) is not { } row
            || row.ENpcData.Any(d => d.RowId != 0 && d.RowId >> 16 is not (1 or 9 or 0xB)))
            return false;
        if (events.Any(e => e == 0))
            return false;
        if (events.Count > 0)
            return true;

        var talk = dataManager.GetExcelSheet<CustomTalk>();
        return row.ENpcData.Any(d => d.RowId >> 16 == 0xB
            && talk.GetRowOrDefault(d.RowId)?.Name.ExtractText().StartsWith("Fes", StringComparison.Ordinal) == true);
    }

    private bool HasEverydayTalk(uint npc) =>
        dataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc) is { } row && row.ENpcData.Any(d => d.RowId >> 16 == 9);

    // No map file puts them anywhere: none of those checked was ever standing at their listed spot. One whose event is
    // running, or who is really there, stays. (Your quest step and markers are asked before this.)
    private unsafe bool Unplaced(uint npc)
    {
        if (objectTable.Any(o => o.BaseId == npc && o.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc && o.IsTargetable))
            return false;

        var game = GameMain.Instance();
        if (game == null)
            return false;

        var events = QuestEvents()[npc].ToList();
        foreach (var running in game->ActiveFestivals)
            if (running.Id != 0 && events.Contains(running.Id))
                return false;
        return true;
    }

    // Placed only for an event that isn't running. False until the zone's files have been read.
    private unsafe bool OutOfSeason(uint zone, uint npc)
    {
        if (!festivalNpcs.TryGetValue(zone, out var read))
            festivalNpcs[zone] = read = Task.Run(() => ReadFestivalNpcs(zone));
        if (!read.IsCompletedSuccessfully)
            return false;

        var eventOnly = EventOnly(npc, out var events);
        if (read.Result.Whole && !read.Result.Ordinary.Contains(npc) && !read.Result.Seasonal.ContainsKey(npc))
            return Unplaced(npc);
        // A resident placed as usual, with everyday talk, stays even though the only quests using them are event ones.
        if (eventOnly && events.Count > 0 && read.Result.Ordinary.Contains(npc) && HasEverydayTalk(npc))
            eventOnly = false;
        if (read.Result.Seasonal.TryGetValue(npc, out var festivals))
            events.AddRange(festivals);
        else if (!eventOnly)
            return false;

        if (events.Count == 0)
            return !config.SeenNpcs.Any(k => k.StartsWith($"{zone}:{npc}:", StringComparison.Ordinal));

        var game = GameMain.Instance();
        if (game == null)
            return false;

        foreach (var running in game->ActiveFestivals)
            if (events.Contains(running.Id))
                return false;
        return true;
    }
}
