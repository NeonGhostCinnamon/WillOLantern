using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// A gathering item's row: the tick box with its timer round it, the name, what's special about it, and on hover
// why. Items that aren't up are faded.
public sealed partial class MapSidebarWindow
{
    private static readonly Vector4 TimerUp = new(0.56f, 0.88f, 0.6f, 1f);

    private sealed record Mark(FontAwesomeIcon Icon, Vector4 Colour, string Why);

    private List<Mark> MarksOf(uint item)
    {
        var marks = new List<Mark>();
        if (NodeContents.IsHidden(dataManager, item))
            marks.Add(new Mark(FontAwesomeIcon.EyeSlash, Theme.Pink, "Hidden: doesn't always show when you open the node.\nA reveal skill brings it out."));

        if (dataManager.GetExcelSheet<Item>().GetRowOrDefault(item) is { } row)
        {
            if (row.AetherialReduce > 0)
                marks.Add(new Mark(FontAwesomeIcon.Flask, new Vector4(0.44f, 0.84f, 0.91f, 1f), "Aetherial reduction: reduce it for materials."));
            if (row.IsCollectable)
                marks.Add(new Mark(FontAwesomeIcon.Box, TimerUp, "Collectable: gathered at a rating, to hand in."));
        }

        if (NodeContents.IsChance(dataManager, item))
            marks.Add(new Mark(FontAwesomeIcon.Dice, new Vector4(0.91f, 0.77f, 0.44f, 1f), "Appears sometimes: turns up by chance here."));
        return marks;
    }

    // The areas of this entry that hold the item, when every one of them is only there some of the time.
    private List<uint> TimedNodes(List<MapEntity> group, uint item)
    {
        var gathering = dataManager.GetExcelSheet<GatheringItem>();
        var holding = group.Select(e => e.DataId).Distinct()
            .Where(id => NodeContents.Rows(dataManager, id).Any(r => gathering.GetRowOrDefault(r)?.Item.RowId == item))
            .ToList();
        return holding.Count > 0 && holding.All(id => timedWindows.Windows(id).Count > 0) ? holding : new List<uint>();
    }

    private static string Span(TimeSpan left) => left.TotalMinutes >= 1
        ? $"{(int)Math.Ceiling(left.TotalMinutes)} min" : $"{Math.Max(1, (int)left.TotalSeconds)} sec";

    // True when the tick changed.
    private bool DrawGatherRow(List<MapEntity> group, string key, uint item, ref bool ticked)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var nodes = TimedNodes(group, item);
        var timer = nodes.Count > 0 ? timedWindows.Progress(nodes) : default;
        var faded = nodes.Count > 0 && !timer.Up;
        if (faded)
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * 0.55f);

        ImGui.BeginGroup();
        var changed = ImGui.Checkbox($"##{key}{item}", ref ticked);
        if (nodes.Count > 0)
            TimerBorder(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), timer.Gone, timer.Up ? TimerUp : Theme.Pink, scale);

        var marks = MarksOf(item);
        void Click(ref bool on)
        {
            if (!ImGui.IsItemClicked())
                return;

            on = !on;
            changed = true;
        }

        // The level, what's special about it, then the name.
        var level = LevelTag(item).TrimEnd();
        if (level.Length > 0)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(level);
            Click(ref ticked);
        }

        foreach (var mark in marks)
        {
            ImGui.SameLine(0f, 6f * scale);
            ImGui.AlignTextToFramePadding();
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                ImGui.TextColored(mark.Colour, mark.Icon.ToIconString());
            Click(ref ticked);
        }

        ImGui.SameLine(0f, 6f * scale);
        ImGui.AlignTextToFramePadding();
        var room = ImGui.GetContentRegionAvail().X;
        var name = ItemName(item);
        if (ImGui.CalcTextSize(name).X > room)
        {
            while (name.Length > 4 && ImGui.CalcTextSize(name + "\u2026").X > room)
                name = name[..^1];
            name += "\u2026";
        }

        ImGui.TextUnformatted(name);
        Click(ref ticked);

        ImGui.EndGroup();
        if (faded)
            ImGui.PopStyleVar();
        if (ImGui.IsItemHovered())
            DrawGatherTooltip(group, item, nodes, timer, marks);
        return changed;
    }

    // Under a ticked item that isn't always there: what to take from its node meanwhile.
    private void DrawFallback(uint item, List<uint> items)
    {
        if (!NodeContents.IsHidden(dataManager, item) && !NodeContents.IsChance(dataManager, item))
            return;

        var others = items.Where(i => i != item && !NodeContents.IsHidden(dataManager, i)).ToList();
        if (others.Count == 0)
            return;

        var chosen = config.GatherFallback.GetValueOrDefault(item);
        ImGui.Indent();
        ImGui.TextColored(others.Contains(chosen) ? Theme.Muted : Theme.AccentText,
            others.Contains(chosen) ? "Backup item:" : "Pick a backup item:");
        Tip("Gathered instead when your item isn't in the node.");
        ImGui.SetNextItemWidth(-1f);
        if (Chevrons.BeginCombo($"##fallback{item}", others.Contains(chosen) ? ItemName(chosen) : "No backup"))
        {
            if (ImGui.Selectable("No backup", !others.Contains(chosen)))
            {
                config.GatherFallback.Remove(item);
                saveConfig();
            }

            foreach (var other in others)
            {
                if (ImGui.Selectable($"{ItemName(other)}##fallback{other}", other == chosen))
                {
                    config.GatherFallback[item] = other;
                    saveConfig();
                    log.Information("[Gather] When {0} isn't there, take {1}.", ItemName(item), ItemName(other));
                }
            }

            ImGui.EndCombo();
        }

        ImGui.Unindent();
    }

    // A line round the tick box that fills clockwise from the top.
    private static void TimerBorder(Vector2 min, Vector2 max, float gone, Vector4 colour, float scale)
    {
        var out2 = new Vector2(2f * scale);
        min -= out2;
        max += out2;
        var draw = ImGui.GetWindowDrawList();
        var middle = new Vector2((min.X + max.X) / 2f, min.Y);
        var path = new[] { middle, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y), min, middle };
        var width = 2f * scale;
        var whole = ((max.X - min.X) * 2f) + ((max.Y - min.Y) * 2f);
        var left = Math.Clamp(gone, 0f, 1f) * whole;
        for (var i = 0; i + 1 < path.Length; i++)
            draw.AddLine(path[i], path[i + 1], ImGui.GetColorU32(Theme.Field), width);
        for (var i = 0; i + 1 < path.Length && left > 0f; i++)
        {
            var length = Vector2.Distance(path[i], path[i + 1]);
            draw.AddLine(path[i], Vector2.Lerp(path[i], path[i + 1], Math.Min(left / length, 1f)), ImGui.GetColorU32(colour), width);
            left -= length;
        }
    }

    private void DrawGatherTooltip(List<MapEntity> group, uint item, List<uint> nodes, (bool Up, TimeSpan Left, float Gone) timer, List<Mark> marks)
    {
        using var plain = Fonts.Plain();
        if (!Hint.Begin("tip:gathering", "Gathering item details"))
            return;
        ImGui.TextColored(Theme.AccentText, ItemName(item));
        var job = group[0].Category == EntityCategory.Mining ? "Miner" : "Botanist";
        var level = LevelText(item).Trim();
        ImGui.TextColored(Theme.Muted, string.Join(" \u00b7 ", new[] { level, job, group[0].Name }.Where(p => p.Length > 0)));

        if (nodes.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(timer.Up ? TimerUp : Theme.Pink, timer.Up ? $"Up now: {Span(timer.Left)} left" : $"Not up: opens in {Span(timer.Left)}");
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, timer.Up ? TimerUp : Theme.Pink);
            ImGui.ProgressBar(timer.Gone, new Vector2(ImGui.GetFontSize() * 14f, ImGui.GetFontSize() * 0.4f), string.Empty);
            ImGui.PopStyleColor();
            static string Clock(double hour) => $"{(int)hour % 24:00}:{(int)Math.Round(hour % 1 * 60):00}";
            var times = nodes.SelectMany(timedWindows.Windows).Distinct().OrderBy(w => w.Start)
                .Select(w => $"{Clock(w.Start)} to {Clock((w.Start + w.Length) % 24)}");
            ImGui.TextColored(Theme.Muted, $"Eorzea {string.Join(", ", times)}");
        }

        if (marks.Count > 0)
        {
            ImGui.Separator();
            foreach (var mark in marks)
            {
                using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                    ImGui.TextColored(mark.Colour, mark.Icon.ToIconString());
                ImGui.SameLine();
                ImGui.TextUnformatted(mark.Why);
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted($"In your bags: {SessionStats.Carried(item)}");
        // Gathering it is what this list is for, so only the other ways are named.
        var other = SourcesOf(item).Where(s => !s.StartsWith("Gathered", StringComparison.Ordinal) && !s.StartsWith("No shop", StringComparison.Ordinal)).ToList();
        if (other.Count > 0)
            ImGui.TextColored(Theme.Muted, $"Also from:\n  {string.Join("\n  ", other)}");
        ImGui.EndTooltip();
    }
}
