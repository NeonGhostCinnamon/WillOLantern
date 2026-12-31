using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace MapSidebar;

// Allied society dailies: pick the societies, and Questionable accepts and does their quests.
public sealed partial class MapSidebarWindow
{
    private static unsafe int SocietyAllowances()
    {
        var quests = QuestManager.Instance();
        return quests == null ? 0 : (int)quests->GetBeastTribeAllowance();
    }

    // Which expansion each society came with and what its dailies are, by its number in the game's list.
    private static (string Expansion, string Work) SocietyKind(uint id) => (
        id switch
        {
            <= 5 => "A Realm Reborn",
            <= 8 => "Heavensward",
            <= 11 => "Stormblood",
            <= 14 => "Shadowbringers",
            <= 17 => "Endwalker",
            <= 20 => "Dawntrail",
            _ => "Newer",
        },
        id switch
        {
            1 or 2 or 3 or 4 or 6 or 7 or 9 or 10 or 12 or 15 or 18 => "combat",
            13 or 16 or 19 => "gathering",
            5 or 8 or 14 or 17 or 20 => "crafting",
            11 => "crafting and gathering",
            _ => string.Empty,
        });

    private bool SocietyMaxed(uint id) =>
        dataManager.GetExcelSheet<Lumina.Excel.Sheets.BeastTribe>().GetRowOrDefault(id) is { } row
        && row.MaxRank > 0 && TribeRank(id) >= row.MaxRank;

    // In the row's right-click menu: leave finished societies out of the list.
    private void SocietiesMenu()
    {
        MenuPart("Show");
        if (!MenuRow(config.HideDoneSocieties ? FontAwesomeIcon.CheckSquare : FontAwesomeIcon.Square,
                "Disable already done", selected: config.HideDoneSocieties))
            return;

        config.HideDoneSocieties = !config.HideDoneSocieties;
        saveConfig();
        log.Information("[Lists] Finished societies {0}.", config.HideDoneSocieties ? "hidden" : "shown");
    }

    private void DrawSocietySection()
    {
        ImGui.TextColored(Theme.Muted, $"{SocietyAllowances()} allowances left today");

        foreach (var expansion in Tribes().OrderBy(t => t.Id).GroupBy(t => SocietyKind(t.Id).Expansion))
        {
            var done = expansion.Count(t => SocietyMaxed(t.Id));
            if (config.HideDoneSocieties && done == expansion.Count())
                continue;

            var open = Chevrons.Tree($"{expansion.Key} ({done}/{expansion.Count()} done)###societies{expansion.Key}");
            DrawSocietyMenu(expansion.Key, expansion.ToList());
            if (!open)
                continue;

            foreach (var tribe in expansion.Where(t => !config.HideDoneSocieties || !SocietyMaxed(t.Id)))
                DrawSociety(tribe);
            ImGui.TreePop();
        }

        if (Manual)
            return;

        var chosen = Tribes().Where(t => config.Societies.Contains(t.Id) && TribeRank(t.Id) > 0 && !SocietyMaxed(t.Id)).ToList();
        if (!HasQuestionable)
        {
            Theme.Wrapped("Load Questionable to have their quests done for you.", Theme.Muted);
            return;
        }

        if (chosen.Count == 0)
        {
            Theme.Wrapped("Tick the societies to do.", Theme.Muted);
            return;
        }

        if (Theme.Button($"Do their quests ({chosen.Count})##societies", new Vector2(BesideCog("Questionable", ImGui.GetFrameHeight()), 0f)))
            StartSocieties(chosen.Select(t => t.Id).ToList(), string.Join(", ", chosen.Select(t => t.Name)));
        if (ImGui.IsItemHovered())
            Hint.Text("Questionable accepts and does their dailies");
        HandoffCog("societies", "Questionable", ImGui.GetFrameHeight());
    }

    // Right-click an expansion: do every society in it that's unlocked and not finished, ticked or not.
    private void DrawSocietyMenu(string expansion, List<Tribe> tribes)
    {
        if (Manual)
            return;

        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem($"##societymenu{expansion}"))
            return;

        using var plain = Fonts.Plain();
        MenuTitle($"Societies : {expansion}");
        var open = tribes.Where(t => TribeRank(t.Id) > 0 && !SocietyMaxed(t.Id)).ToList();
        if (!HasQuestionable)
            ImGui.TextColored(Theme.Muted, "Load Questionable to do their quests.");
        else if (open.Count == 0)
            ImGui.TextColored(Theme.Muted, tribes.All(t => SocietyMaxed(t.Id)) ? "Congratulations, these are done!" : "Unlock these societies first.");
        else if (MenuRow(FontAwesomeIcon.Play, $"Do their quests ({open.Count})"))
            StartSocieties(open.Select(t => t.Id).ToList(), string.Join(", ", open.Select(t => t.Name)));

        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    // One society: tick it for its dailies, unless there's nothing left to do or it isn't unlocked yet.
    private void DrawSociety(Tribe tribe)
    {
        var rank = TribeRank(tribe.Id);
        var maxed = SocietyMaxed(tribe.Id);
        var locked = rank == 0;
        var here = tribe.Zone == clientState.TerritoryType;
        var work = SocietyKind(tribe.Id).Work;
        var indent = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;

        var picked = !maxed && !locked && config.Societies.Contains(tribe.Id);
        ImGui.BeginDisabled(maxed || locked);
        if (ImGui.Checkbox($"{tribe.Name}{(locked ? string.Empty : $" \u00b7 rank {rank}")}##society{tribe.Id}", ref picked))
        {
            if (picked)
                config.Societies.Add(tribe.Id);
            else
                config.Societies.Remove(tribe.Id);
            saveConfig();
        }

        ImGui.EndDisabled();
        if (!maxed && !locked && ImGui.IsItemHovered())
            Hint.Text(here ? "Their quests are in this zone" : $"Their quests are in {ZoneName(tribe.Zone)}");

        if (!Manual && !locked)
        {
            var button = ImGui.GetFrameHeight() * 0.9f;
            ImGui.SameLine(Math.Max(ImGui.GetContentRegionMax().X - button - 1f, 0f));
            if (Theme.AccentIcon($"##tribe{tribe.Id}", here ? FontAwesomeIcon.MapMarkerAlt : FontAwesomeIcon.LocationArrow,
                    Theme.Muted, Theme.AccentText, button))
            {
                if (here)
                {
                    StopAll();
                    WalkTo("the society", tribe.At);
                }
                else
                {
                    TeleportNear(tribe.Zone);
                }
            }

            if (ImGui.IsItemHovered())
                Hint.Text(here ? "Go to them" : $"Teleport to {ZoneName(tribe.Zone)}");
        }

        ImGui.Indent(indent);
        ImGui.TextColored(Theme.Muted, here ? $"{work} \u00b7 here" : work);
        if (maxed)
        {
            Theme.Wrapped("Congratulations, these are done!", Theme.Muted);
        }
        else if (locked)
        {
            Theme.Wrapped("Unlock this society first", Theme.Muted);
            if (!Manual && HasQuestionable)
            {
                if (Theme.SmallButton($"Unlock with Questionable##society{tribe.Id}"))
                    StartSocieties(new List<uint> { tribe.Id }, tribe.Name);
                if (ImGui.IsItemHovered())
                    Hint.Text("Questionable does the quests that unlock them, then their dailies");
            }
        }

        ImGui.Unindent(indent);
    }

    private void StartSocieties(List<uint> ids, string names)
    {
        StopAll();
        // Questionable takes each society by its number in the game's own list.
        var societies = ids.Select(id => id.ToString()).ToList();
        try
        {
            askedQuestionable = Plugin.PluginInterface.GetIpcSubscriber<List<string>, bool>("Questionable.StartDailies")
                .InvokeFunc(societies);
            log.Information("[Handoff] Questionable asked to do society dailies for {0}: {1}.", names, askedQuestionable ? "started" : "refused");
            if (askedQuestionable)
            {
                navStatus = $"Questionable is doing dailies for {names}.";
                switcher.Say?.Invoke(navStatus);
                return;
            }

            // Its dry run says why not.
            var preview = Plugin.PluginInterface.GetIpcSubscriber<List<string>, string>("Questionable.PreviewDailies")
                .InvokeFunc(societies);
            var reason = string.Empty;
            if (preview.Length > 0)
            {
                using var json = System.Text.Json.JsonDocument.Parse(preview);
                if (json.RootElement.TryGetProperty("StopReason", out var stop) && stop.ValueKind == System.Text.Json.JsonValueKind.String)
                    reason = stop.GetString() ?? string.Empty;
            }

            navStatus = reason.Length > 0 ? $"Questionable didn't start: {reason}" : "Questionable didn't start the dailies. It may be busy.";
        }
        catch (Exception ex) when (ex is Dalamud.Plugin.Ipc.Exceptions.IpcError or System.Text.Json.JsonException)
        {
            log.Warning(ex, "[Handoff] Questionable didn't take the society dailies.");
            navStatus = "Questionable didn't answer. It may need updating.";
        }

        switcher.Say?.Invoke(navStatus);
    }
}
