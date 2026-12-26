using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using TargetSystem = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem;

namespace MapSidebar;

// The muting rows of a player's menu. Will-o-Muter does the muting; this only asks it to.
public sealed partial class MapSidebarWindow
{
    // The name Will-o-Muter answers under, or empty when the copy running can't be asked.
    private string muterAsks = string.Empty;

    private static bool MuterRunning => PluginSwitch.Loaded("WillOMuter") || PluginSwitch.Loaded("WillOMuterTest");

    // Once as the menu opens, not every frame: an unanswered question throws.
    private void FindMuter()
    {
        muterAsks = string.Empty;
        foreach (var name in new[] { "WillOMuter", "WillOMuterTest" })
        {
            try
            {
                Plugin.PluginInterface.GetIpcSubscriber<int>($"{name}.ApiVersion").InvokeFunc();
                muterAsks = name;
                return;
            }
            catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
            {
            }
        }
    }

    private bool MuterSwitchedOn()
    {
        try
        {
            return Plugin.PluginInterface.GetIpcSubscriber<bool>($"{muterAsks}.IsSwitchedOn").InvokeFunc();
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
        {
            return true;
        }
    }

    private bool AskMuter<T>(string what, T about)
    {
        try
        {
            return Plugin.PluginInterface.GetIpcSubscriber<T, bool>($"{muterAsks}.{what}").InvokeFunc(about);
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError ex)
        {
            log.Warning(ex, "[Settings] Will-o-Muter didn't answer {0}.", what);
            return false;
        }
    }

    private void TellMuter<T>(string what, T about, bool on)
    {
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<T, bool, bool>($"{muterAsks}.{what}").InvokeFunc(about, on);
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError ex)
        {
            log.Warning(ex, "[Settings] Will-o-Muter didn't answer {0}.", what);
        }
    }

    private unsafe void MuteRows(IPlayerCharacter person, bool mine)
    {
        if (ImGui.IsWindowAppearing())
            FindMuter();

        if (!MuterRunning)
        {
            var installed = PluginSwitch.Installed("WillOMuter");
            if (MenuRow(FontAwesomeIcon.VolumeMute, installed ? "Will-o-Muter is off" : "Get Will-o-Muter to mute"))
            {
                Plugin.PluginInterface.OpenPluginInstallerTo(installed ? PluginInstallerOpenKind.InstalledPlugins
                    : PluginInstallerOpenKind.AllPlugins, "Will-o-Muter");
            }

            MuterTip();

            return;
        }

        MenuPart("Mute");
        if (muterAsks.Length > 0 && !MuterSwitchedOn())
            ImGui.TextColored(Theme.Muted, "Will-o-Muter is switched off");

        var name = person.Name.TextValue;
        var world = person.HomeWorld.RowId;
        if (!mine && muterAsks.Length > 0)
        {
            bool muted;
            try
            {
                muted = Plugin.PluginInterface.GetIpcSubscriber<string, uint, bool>($"{muterAsks}.IsPersonMuted").InvokeFunc(name, world);
            }
            catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
            {
                muted = false;
            }

            if (MenuRow(FontAwesomeIcon.VolumeMute, muted ? "Remove from mutelist" : "Add to mutelist"))
            {
                try
                {
                    Plugin.PluginInterface.GetIpcSubscriber<string, uint, bool, bool>($"{muterAsks}.SetPersonMuted").InvokeFunc(name, world, !muted);
                }
                catch (Dalamud.Plugin.Ipc.Exceptions.IpcError ex)
                {
                    log.Warning(ex, "[Settings] Will-o-Muter didn't take the mutelist change.");
                }
            }

            MuterTip();
        }
        else if (!mine)
        {
            var add = MenuRow(FontAwesomeIcon.VolumeMute, "Add to mutelist");
            MuterTip();
            if (add)
            {
                // The released Muter only has its command, which works on your target: borrow it for a moment.
                var targets = TargetSystem.Instance();
                if (targets != null)
                {
                    var was = targets->Target;
                    var thing = (GameObject*)person.Address;
                    targets->Target = thing;
                    // Never on somebody else: only if the target really changed to them.
                    if (targets->Target == thing)
                        commands.ProcessCommand("/wommlist");
                    targets->Target = was;
                }
            }
        }

        var who = (Character*)person.Address;
        var minion = (GameObject*)who->CompanionData.CompanionObject;
        if (minion != null)
        {
            MenuPart($"Minion: {minion->NameString}");
            var muted = muterAsks.Length > 0 && AskMuter("IsMinionMuted", person.GameObjectId);
            if (MenuRow(FontAwesomeIcon.VolumeMute, muted ? "Unmute this minion" : "Mute this minion", muterAsks.Length > 0))
                TellMuter("SetMinionMuted", person.GameObjectId, !muted);
            MuterTip(true);
        }

        var emote = (uint)who->EmoteController.EmoteId;
        if (emote != 0 && dataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>().GetRowOrDefault(emote) is { } row
            && row.Name.ExtractText() is { Length: > 0 } doing)
        {
            MenuPart($"Emote: {doing}");
            var muted = muterAsks.Length > 0 && AskMuter("IsEmoteMuted", emote);
            if (MenuRow(FontAwesomeIcon.VolumeMute, muted ? "Unmute this emote" : "Mute this emote", muterAsks.Length > 0))
                TellMuter("SetEmoteMuted", emote, !muted);
            MuterTip(true);
        }
    }

    // Whose doing the muting is, on every row about it.
    private void MuterTip(bool needsAsking = false)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(needsAsking && muterAsks.Length == 0 ? "Uses Will-o-Muter\nNeeds its next update" : "Uses Will-o-Muter");
    }
}
