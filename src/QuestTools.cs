using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Quests handed to Questionable, and the beast tribes (the game calls them tribal quests).
public sealed partial class MapSidebarWindow
{
    private static bool HasQuestionable =>
        Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "Questionable" && p.IsLoaded);

    // Set while a quest we handed over may still be running, so Stop reaches it.
    private bool askedQuestionable;

    private readonly Dictionary<uint, bool> questPaths = new();

    // Questionable knows a quest by the game's row number without the 65536.
    private static string QuestionableId(uint row) => (row & 0xFFFF).ToString();

    private bool QuestionableCan(uint row)
    {
        if (questPaths.TryGetValue(row, out var known))
            return known;

        try
        {
            return questPaths[row] = Plugin.PluginInterface.GetIpcSubscriber<string, bool>("Questionable.HasQuestPath")
                .InvokeFunc(QuestionableId(row));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Handoff] Questionable couldn't say whether it has quest {0}.", row);
            return questPaths[row] = false;
        }
    }

    // Whether the chosen plugin can be handed this quest.
    private bool CanHandOff(uint row) => config.QuestPlugin switch
    {
        "questionable" => HasQuestionable && QuestionableCan(row),
        "custom" => config.QuestCommand.TrimStart().StartsWith('/'),
        _ => false,
    };

    private string QuestDoer => config.QuestPlugin == "custom" ? "your command" : "Questionable";

    private void HandOffQuest(uint row, string name)
    {
        if (Manual)
            return;

        if (config.QuestPlugin == "custom")
        {
            StopAll();
            var command = config.QuestCommand.Replace("{quest}", name).Trim();
            var sent = Plugin.Commands.ProcessCommand(command);
            log.Information("[Handoff] Sent '{0}': {1}.", command, sent ? "taken" : "no such command");
            if (!sent)
                switcher.Say?.Invoke("That quest command wasn't recognised.");
            return;
        }

        StopAll();
        try
        {
            askedQuestionable = Plugin.PluginInterface.GetIpcSubscriber<string, bool>("Questionable.StartSingleQuest")
                .InvokeFunc(QuestionableId(row));
            log.Information("[Handoff] Questionable asked to do {0}: {1}.", name, askedQuestionable ? "started" : "refused");
            switcher.Say?.Invoke(askedQuestionable ? $"Questionable is doing {name}." : $"Questionable can't start {name} yet.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Handoff] Questionable didn't take {0}.", name);
            switcher.Say?.Invoke("Questionable didn't answer.");
        }
    }

    private void StopQuestionable()
    {
        if (!askedQuestionable)
            return;

        askedQuestionable = false;
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<string, bool>("Questionable.Stop").InvokeFunc("Will-o-Lantern");
            log.Information("[Handoff] Questionable told to stop.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Handoff] Questionable didn't stop.");
        }
    }

    private sealed record Tribe(uint Id, string Name, uint Zone, Vector3 At);

    private List<Tribe>? tribes;

    private List<Tribe> Tribes() => tribes ??= dataManager.GetExcelSheet<BeastTribe>()
        .Where(t => t.RowId > 0 && t.Level.ValueNullable is { } level && level.Territory.RowId != 0)
        .Select(t =>
        {
            var level = t.Level.Value;
            var name = t.Name.ExtractText();
            return new Tribe(t.RowId, name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : name, level.Territory.RowId,
                new Vector3(level.X, level.Y, level.Z));
        })
        .ToList();

    // 0 for a tribe you haven't unlocked.
    private static unsafe int TribeRank(uint tribe)
    {
        var quests = QuestManager.Instance();
        var work = quests == null ? null : quests->GetBeastReputationById(tribe);
        return work == null ? 0 : work->Rank & 0x7F;
    }

    private void TeleportNear(uint zone)
    {
        ReadJumps();
        if (jumps.FirstOrDefault(j => j.Zone == zone) is { } jump)
            TeleportTo(jump);
        else
            switcher.Say?.Invoke($"No aetheryte you've attuned to in {ZoneName(zone)}.");
    }
}
