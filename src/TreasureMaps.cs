using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// The treasure maps found by gathering, and the node areas each turns up at. The game's sheets don't join the two;
/// the table is from GatherBuddy Reborn (Apache 2.0), GatherBuddy.GameData/Data/HiddenMaps.cs.
/// </summary>
public static class TreasureMaps
{
    public static readonly (uint Map, uint[] Nodes)[] All =
    {
        (6688, new uint[] { 20, 49, 137, 140, 141, 180 }),
        (6689, new uint[] { 46, 142, 143, 185, 186 }),
        (6690, new uint[] { 198, 294, 197, 147, 199, 149, 189, 284, 210, 209, 150, 151 }),
        (6691, new uint[] { 198, 294, 197, 147, 199, 149, 189, 284, 210, 209, 150, 151 }),
        (6692, new uint[] { 198, 294, 197, 147, 199, 149, 189, 284, 210, 209, 150, 151 }),
        (12241, new uint[] { 295, 287, 297, 286, 298, 296, 288, 285 }),
        (12242, new uint[] { 391, 356, 354, 358, 352, 359, 361, 360, 300, 351, 353, 355 }),
        (12243, new uint[] { 391, 356, 354, 358, 352, 359, 361, 360, 300, 351, 353, 355 }),
        (17835, new uint[] { 514, 513, 517, 516, 519, 529, 493, 491, 495 }),
        (17836, new uint[] { 514, 513, 517, 516, 519, 529, 493, 491, 495 }),
        (26744, new uint[] { 621, 620, 625, 623, 596, 648, 598, 600, 602 }),
        (26745, new uint[] { 621, 620, 625, 623, 596, 648, 598, 600, 602 }),
        (36611, new uint[] { 847, 848, 825, 826 }),
        (36612, new uint[] { 847, 848, 825, 826 }),
        (39591, new uint[] { 846, 844, 824, 823 }),
        (43556, new uint[] { 981, 983, 985, 989, 990, 991, 1001, 1002, 1003 }),
        (43557, new uint[] { 981, 983, 985, 989, 990, 991, 1001, 1002, 1003 }),
        (46185, new uint[] { 1004, 1019 }),
    };
}

// In the Toolbox: pick a map, then go gathering for it. Deciphering and digging stay with you.
public sealed partial class MapSidebarWindow
{
    private List<(uint Item, string Name, int Level, List<(uint Zone, string Job, int Level)> Places)>? mapList;

    private List<(uint Item, string Name, int Level, List<(uint Zone, string Job, int Level)> Places)> Maps()
    {
        if (mapList != null)
            return mapList;

        var items = dataManager.GetExcelSheet<Item>();
        var bases = dataManager.GetExcelSheet<GatheringPointBase>();
        var points = dataManager.GetExcelSheet<GatheringPoint>();
        mapList = new();
        foreach (var (map, nodes) in TreasureMaps.All)
        {
            var places = new List<(uint Zone, string Job, int Level)>();
            foreach (var point in points)
            {
                var id = point.GatheringPointBase.RowId;
                if (point.TerritoryType.RowId > 1 && nodes.Contains(id) && bases.GetRowOrDefault(id) is { } node)
                    places.Add((point.TerritoryType.RowId, node.GatheringType.RowId < 2 ? "Mining" : "Botany", node.GatheringLevel));
            }

            var name = items.GetRowOrDefault(map)?.Name.ExtractText() ?? string.Empty;
            if (name.Length > 0 && places.Count > 0)
                mapList.Add((map, name, places.Min(p => p.Level),
                    places.Distinct().GroupBy(p => (p.Zone, p.Job)).Select(g => g.First()).OrderBy(p => p.Level).ToList()));
        }

        return mapList;
    }

    private bool mapReady;
    private long mapAsked;

    // A map could be gathered now: the game's allowance is up and none is in your bags.
    private unsafe bool MapReady()
    {
        if (Environment.TickCount64 - mapAsked < 1000)
            return mapReady;

        mapAsked = Environment.TickCount64;
        var state = UIState.Instance();
        return mapReady = clientState.IsLoggedIn && state != null && state->GetNextMapAllowanceDateTime() <= DateTime.UtcNow
            && !Maps().Any(m => SessionStats.Carried(m.Item) > 0);
    }

    // The row in the Toolbox, with a 1 and a flash while there's a map to be had.
    private void DrawTreasureRow(string section)
    {
        var ready = MapReady();
        var waiting = config.FlashTreasure && ready;
        headerMenu = TreasureMenu;
        flashCount = waiting;
        var open = Header(!ready ? "Treasure maps (0)###treasure" : waiting ? "Treasure maps (1)###treasure" : "Treasure maps###treasure", section);
        headerMenu = null;
        flashCount = false;
        if (open)
            DrawTreasureSection();
    }

    // In the row's right-click menu.
    private void TreasureMenu()
    {
        MenuPart("Flash");
        var on = config.FlashTreasure;
        if (ImGui.Checkbox("Flash when a map can be gathered", ref on))
        {
            config.FlashTreasure = on;
            saveConfig();
        }
    }

    private unsafe void DrawTreasureSection()
    {
        var maps = Maps();
        if (maps.Count == 0 || !clientState.IsLoggedIn)
        {
            Theme.Wrapped("No maps to show.", Theme.Muted);
            return;
        }

        var held = maps.FirstOrDefault(m => SessionStats.Carried(m.Item) > 0);
        var state = UIState.Instance();
        var wait = state == null ? TimeSpan.Zero : state->GetNextMapAllowanceDateTime() - DateTime.UtcNow;
        if (held.Item != 0)
            Theme.Wrapped($"You're holding a {held.Name}. Decipher it before gathering another.", Theme.Pink);
        else if (wait > TimeSpan.Zero && wait < TimeSpan.FromDays(2))
            Theme.Wrapped($"Next map in {(int)wait.TotalHours}h {wait.Minutes}m.", Theme.Muted);
        else
            Theme.Wrapped("A map can be gathered now.", Theme.Text);

        var picked = maps.FindIndex(m => m.Item == config.TreasureMap);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.BeginCombo("##treasuremap", picked < 0 ? "Pick a map" : $"{maps[picked].Name} \u00b7 Lv {maps[picked].Level}"))
        {
            foreach (var map in maps)
            {
                if (ImGui.Selectable($"{map.Name} \u00b7 Lv {map.Level}##map{map.Item}", map.Item == config.TreasureMap))
                {
                    config.TreasureMap = map.Item;
                    saveConfig();
                }
            }

            ImGui.EndCombo();
        }

        if (picked < 0 || held.Item != 0)
            return;

        var (item, _, _, places) = maps[picked];
        foreach (var (zone, job, _) in places)
            DrawMapPlace(item, zone, $"{job}", zone == clientState.TerritoryType);

        ImGui.TextColored(Theme.Muted, "Maps are down to luck.");
        if (ImGui.IsItemHovered())
            Hint.Text("A map only turns up now and then, so it can take a number of nodes.\nNodes without one are worked for shards, so that new ones come up.");
    }

    // One card to a place: the zone, what it's gathered as under it, and the button out on the right.
    private void DrawMapPlace(uint item, uint zone, string job, bool here)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var pad = 6f * scale;
        var line = ImGui.GetTextLineHeight();
        var height = (line * 2f) + (pad * 2f);
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + new System.Numerics.Vector2(width, height), ImGui.GetColorU32(Theme.GlassHover), 6f * scale);

        var can = here || CanTeleport(zone);
        var verb = Manual ? "Move" : "Gather";
        var wide = can ? ImGui.CalcTextSize(verb).X + (18f * scale) : 0f;
        var name = ZoneName(zone);
        draw.PushClipRect(at, at + new System.Numerics.Vector2(width - wide - (pad * 2f), height), true);
        draw.AddText(at + new System.Numerics.Vector2(pad, pad), ImGui.GetColorU32(Theme.Text), name);
        draw.AddText(at + new System.Numerics.Vector2(pad, pad + line), ImGui.GetColorU32(Theme.Muted), here ? $"{job} \u00b7 here" : job);
        draw.PopClipRect();

        ImGui.InvisibleButton($"##place{zone}{job}", new System.Numerics.Vector2(MathF.Max(width - wide - (pad * 2f), 1f), height));
        if (ImGui.IsItemHovered())
            Hint.Text(can ? $"{name}, {job}" : $"{name}: you can't teleport there yet.");
        if (can)
        {
            ImGui.SetCursorScreenPos(at + new System.Numerics.Vector2(width - wide - pad, (height - line) / 2f));
            if (Theme.SmallButton($"{verb}##map{zone}{job}"))
                StartMap(item, zone, job);
            if (ImGui.IsItemHovered())
                Hint.Text(here ? $"{verb} here" : $"Teleport there and {verb.ToLowerInvariant()}");
        }

        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new System.Numerics.Vector2(width, height));
    }

    private void StartMap(uint item, uint zone, string job)
    {
        if (!Offer($"Treasure map ({job})", () => StartMap(item, zone, job), zone, travels: true))
            GoDo(zone, () => GatherMap(item, job), evenManual: true);
    }

    // Once in the right zone: the areas there that can hold the map, gathered for it alone.
    private void GatherMap(uint map, string job)
    {
        var nodes = TreasureMaps.All.First(m => m.Map == map).Nodes;
        // Only the kind of node on the card you pressed: a map can be in both.
        var kind = job == "Mining" ? EntityCategory.Mining : EntityCategory.Botany;
        var spots = MapDataSource.Load(clientState.TerritoryType, dataManager, log)
            .Where(e => e.Category == kind && nodes.Contains(e.DataId) && e.HasPosition)
            .ToList();
        log.Information("[Gather] Treasure map {0}: {1} areas here.", ItemName(map), spots.Count);
        if (spots.Count == 0)
            navStatus = "Lantern has no node spots for that map here.";
        else if (Manual)
            MoveTo(spots);
        else
            // Lantern does this one itself: it works the nodes without a map too, which a plugin asked for the map wouldn't.
            StartGather(spots, new List<uint> { map }, 1, own: true);
    }
}
