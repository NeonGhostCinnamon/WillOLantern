using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace MapSidebar;

// How the main list is laid out: lists under a heading for what they're for, each a slim row with an icon and a count.
public sealed partial class MapSidebarWindow
{
    private static readonly (string Name, string[] Sections)[] ListGroups =
    {
        ("Social", new[] { "npc", "players" }),
        ("Adventuring", new[] { "monster", "hunt", "fate", "quest" }),
        ("Exploring", new[] { "gathering", "aether", "sight" }),
    };

    // The tools and your tabs all count as one group.
    private static string GroupOf(string section) =>
        ListGroups.FirstOrDefault(g => g.Sections.Contains(section)).Name ?? "Toolbox";

    // Whether a list has anything to show here. Ones you fill from inside them are always worth their row.
    private bool HasSomething(string section)
    {
        bool Any(params EntityCategory[] kinds) => groupedEntities.Values.Any(g => kinds.Contains(g[0].Category)
            && (searchText.Length == 0 || Matches(g, searchText)));

        switch (section)
        {
            case "npc":
                return Any(EntityCategory.Npc, EntityCategory.Vendor, EntityCategory.Repair, EntityCategory.CardPlayer);
            case "monster":
                return Any(EntityCategory.Monster);
            case "hunt":
                return Any(EntityCategory.HuntMark);
            case "fate":
                return Any(EntityCategory.Fate);
            case "aether":
                return Any(EntityCategory.AetherCurrent);
            case "gathering":
                return Any(EntityCategory.Mining, EntityCategory.Botany, EntityCategory.Fishing);
            case "quest":
                ReadQuests();
                return quests.Count > 0;
            case "players":
                return objectTable.LocalPlayer != null;
            case "sight":
                ReadSights();
                return sights.Count > 0;
            case "favourites":
                return config.Favourites.Count > 0;
            case "societies":
                return Tribes().Count > 0;
            default:
                return true;
        }
    }

    private static void GroupHeading(string name)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Dummy(new Vector2(0f, 3f * scale));
        using (Fonts.Push(Fonts.Nunito, 115))
            ImGui.TextColored(Vector4.One, name);
        var from = ImGui.GetCursorScreenPos() - new Vector2(0f, ImGui.GetStyle().ItemSpacing.Y / 2f);
        ImGui.GetWindowDrawList().AddLine(from, from + new Vector2(ImGui.GetContentRegionAvail().X, 0f),
            ImGui.GetColorU32(Theme.Muted with { W = 0.35f }), scale);
    }

    private static FontAwesomeIcon RowIcon(string? section, EntityCategory[] categories) => section switch
    {
        "npc" => FontAwesomeIcon.Users,
        "quest" => FontAwesomeIcon.Scroll,
        "monster" => FontAwesomeIcon.Paw,
        "hunt" => FontAwesomeIcon.Crosshairs,
        "fate" => FontAwesomeIcon.Star,
        "gathering" => FontAwesomeIcon.Leaf,
        "aether" => FontAwesomeIcon.Gem,
        "sight" => FontAwesomeIcon.Binoculars,
        "players" => FontAwesomeIcon.UserFriends,
        "favourites" => FontAwesomeIcon.Heart,
        "sets" => FontAwesomeIcon.Bookmark,
        "shopping" => FontAwesomeIcon.ShoppingBasket,
        "bills" => FontAwesomeIcon.Coins,
        "log" => FontAwesomeIcon.Book,
        "zones" => FontAwesomeIcon.MapMarkedAlt,
        "fashion" => FontAwesomeIcon.Tshirt,
        "timers" => FontAwesomeIcon.Clock,
        "societies" => FontAwesomeIcon.Handshake,
        "relic" => FontAwesomeIcon.Khanda,
        { } => FontAwesomeIcon.Folder,
        null => categories.FirstOrDefault() switch
        {
            EntityCategory.Npc => FontAwesomeIcon.User,
            EntityCategory.Vendor => FontAwesomeIcon.ShoppingBag,
            EntityCategory.Repair => FontAwesomeIcon.Hammer,
            EntityCategory.CardPlayer => FontAwesomeIcon.Clone,
            EntityCategory.Mining => FontAwesomeIcon.Mountain,
            EntityCategory.Botany => FontAwesomeIcon.Seedling,
            EntityCategory.Fishing => FontAwesomeIcon.Fish,
            _ => FontAwesomeIcon.Circle,
        },
    };

    // Takes the "(12)" out of a title, to be shown as a count at the end of the row instead.
    private static (string Title, string Count) SplitCount(string label)
    {
        var found = Regex.Match(label, @" \((\d+)\)");
        return found.Success ? (label.Remove(found.Index, found.Length), found.Groups[1].Value) : (label, string.Empty);
    }

    // A row's words cut to the width there is. A countdown at the end ("in 4 min", "now") is what matters, so it stays.
    private static string FitRow(string title, float wide)
    {
        var cut = title.IndexOf("###", StringComparison.Ordinal);
        var (words, id) = cut < 0 ? (title, string.Empty) : (title[..cut], title[cut..]);
        if (ImGui.CalcTextSize(words).X <= wide)
            return title;

        var ending = Regex.Match(words, @" (in \d+ min|now)$").Value;
        words = words[..^ending.Length];
        while (words.Length > 1 && ImGui.CalcTextSize($"{words}\u2026{ending}").X > wide)
            words = words[..^1];
        return $"{words.TrimEnd()}\u2026{ending}{id}";
    }

    // The icon goes where the padding before the name left room for it; the count sits at the right end.
    // The hover text of a row with a number: what the number is counting.
    private unsafe string CountWhy(string? section, EntityCategory[] categories, string count)
    {
        static string Listed(string heading, IEnumerable<string> names)
        {
            var all = names.ToList();
            var more = all.Count > 12 ? $"\n  and {all.Count - 12} more" : string.Empty;
            return all.Count == 0 ? heading : $"{heading}\n  {string.Join("\n  ", all.Take(12))}{more}";
        }

        switch (section)
        {
            case "favourites":
                return Listed($"{count} favourites", config.Favourites.Select(k => k[(k.LastIndexOf('|') + 1)..]));
            case "sets":
                return Listed($"{count} saved sets", config.SavedSets.Keys);
            case "shopping":
                return Listed($"{count} on your shopping list", config.Shopping.Select(s => ItemName(s.Item)));
            case "bills":
                var hunts = MobHunt.Instance();
                if (hunts == null)
                    break;
                var (daily, weekly) = CountBills(hunts);
                return $"{count} hunt bills still to do\n  Daily: {daily.Done} of {daily.Total} done\n  Weekly: {weekly.Done} of {weekly.Total} done";
            case "societies":
                return $"{count} allied society quest allowances left today";
            case "timers":
                return $"{count} timers and countdowns on your list";
            case "players":
                return $"{count} players listed";
            case "quest":
                return Listed($"{count} quests to pick up here", quests.Select(q => q.Name));
            case "sight":
                return Listed($"{count} sightseeing spots you can do right now", sights.Where(s => !s.Seen && s.Wait == TimeSpan.Zero).Select(s => s.Name));
            case "fashion":
                return $"1 Fashion Report to hand in: week {config.FashionWeek} isn't marked done.\nLeft click opens Fashion Report window\nRight click for information";
        }

        if (config.ExtraTabs.FirstOrDefault(t => $"tab:{t.Id}" == section) is { } tab)
            return Listed($"{count} saved in this tab", tab.Entries.Select(e => e.Name));

        return Listed($"{count} listed in this zone", groupedEntities.Values
            .Where(g => categories.Contains(g[0].Category) && (searchText.Length == 0 || Matches(g, searchText)))
            .Select(g => g[0].Name));
    }

    // Set for the one row whose count should pulse gold.
    private static bool flashCount;

    private static void DressRow(FontAwesomeIcon icon, string count, bool lit = false)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var line = ImGui.GetTextLineHeight();
        var mark = count == "0" ? Theme.Muted : Theme.AccentText;
        // Just after the chevron; the name's own start is a little further on, which the spaces allow for.
        var x = min.X + ImGui.GetFontSize() + ImGui.GetStyle().FramePadding.X;
        // Crystals & Currents gets the ringed crystal the map uses, rather than a symbol from the icon font.
        if (icon == FontAwesomeIcon.Gem)
        {
            Icons.RowCrystal(draw, new Vector2(x + (line / 2f), (min.Y + max.Y) / 2f), line * 0.6f,
                ImGui.GetColorU32(mark));
        }
        else
        {
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                var size = ImGui.CalcTextSize(icon.ToIconString());
                draw.AddText(new Vector2(x, (min.Y + max.Y - size.Y) / 2f), ImGui.GetColorU32(mark), icon.ToIconString());
            }
        }

        if (count.Length == 0)
            return;

        var wide = Math.Max(ImGui.CalcTextSize(count).X + (12f * scale), line + (8f * scale));
        var at = new Vector2(max.X - wide - (5f * scale), (min.Y + max.Y - line) / 2f);
        var fill = lit ? Theme.Pink : Theme.Field;
        var ink = count == "0" ? Theme.Muted : lit ? new Vector4(0.17f, 0.08f, 0.12f, 1f) : Theme.Text;
        if (flashCount)
        {
            var glow = FlashNow();
            fill = Vector4.Lerp(fill, FlashGold, glow);
            ink = Vector4.Lerp(ink, new Vector4(0.16f, 0.1f, 0.02f, 1f), glow);
            var spread = new Vector2(3f * scale);
            draw.AddRectFilled(at - spread, at + new Vector2(wide, line) + spread, ImGui.GetColorU32(FlashGold with { W = 0.35f * glow }), (line / 2f) + spread.X);
        }

        draw.AddRectFilled(at, at + new Vector2(wide, line), ImGui.GetColorU32(fill), line / 2f);
        draw.AddText(at + new Vector2((wide - ImGui.CalcTextSize(count).X) / 2f, 0f), ImGui.GetColorU32(ink), count);
    }
}
