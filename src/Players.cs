using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using TargetSystem = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem;

using FontAwesomeIcon = Dalamud.Interface.FontAwesomeIcon;

namespace MapSidebar;

// Who is around you, with friends and Free Company members set apart. Names are never logged.
public sealed partial class MapSidebarWindow
{
    // Nearest first, within your radius when one is set.
    private List<IPlayerCharacter> NearbyPlayers()
    {
        var me = objectTable.LocalPlayer;
        if (me == null)
            return new();

        return objectTable.OfType<IPlayerCharacter>()
            .Where(p => p.GameObjectId != me.GameObjectId
                && (config.PlayerRadius == 0 || Vector3.Distance(me.Position, p.Position) <= config.PlayerRadius)
                && !(config.HideBlacklisted && Blacklisted(p)))
            .OrderBy(p => Vector3.DistanceSquared(me.Position, p.Position))
            .ToList();
    }

    // Asks the game's own blacklist, which covers a whole account or a single character.
    private static unsafe bool Blacklisted(IPlayerCharacter player)
    {
        var blacklist = InfoProxyBlacklist.Instance();
        var chara = (Character*)player.Address;
        return blacklist != null && chara != null
            && blacklist->GetBlockResultType(chara->AccountId, chara->ContentId) != InfoProxyBlacklist.BlockResultType.NotBlocked;
    }

    private sealed record Nearby(ulong Id, string Name, Vector3 At, int Group);

    // While paused, the list as it was: names stay put so you can pick one.
    private List<Nearby>? heldPlayers;

    private string playerSearch = string.Empty;
    private List<Nearby> listed = new();
    private long listedAt;
    // Who is in the object table this frame, gathered once rather than searched again for every name.
    private readonly Dictionary<ulong, IPlayerCharacter> livePlayers = new();

    // Worked out twice a second; the header, the list and its count all share it.
    private List<Nearby> ListedPlayers()
    {
        if (Environment.TickCount64 - listedAt < 500)
            return listed;
        listedAt = Environment.TickCount64;

        var me = objectTable.LocalPlayer;
        var tag = me?.CompanyTag.TextValue ?? string.Empty;
        // 0 friends, 1 Free Company, 2 anyone else. A tag can be shared between worlds, so your home world has to match too.
        return listed = NearbyPlayers().Select(p => new Nearby(p.GameObjectId, p.Name.TextValue, p.Position,
            p.StatusFlags.HasFlag(StatusFlags.Friend) ? 0
                : tag.Length > 0 && p.CompanyTag.TextValue == tag && p.HomeWorld.RowId == me?.HomeWorld.RowId ? 1 : 2)).ToList();
    }

    private (float Left, float Right, float Y, int Frames)? menuBeside;

    // The game draws its menus under plugin windows, so one opened from the list is moved to stand next to it.
    private unsafe void PlaceGameMenu()
    {
        if (menuBeside is not { } want)
            return;

        menuBeside = want.Frames > 1 ? want with { Frames = want.Frames - 1 } : null;
        var manager = RaptureAtkUnitManager.Instance();
        var menu = manager == null ? null : manager->GetAddonByName("ContextMenu");
        if (menu == null || !menu->IsVisible)
            return;

        var width = menu->GetScaledWidth(true);
        var height = menu->GetScaledHeight(true);
        var screen = ImGuiHelpers.MainViewport.Size;
        var x = want.Right + width <= screen.X ? want.Right : Math.Max(want.Left - width, 0f);
        var y = Math.Clamp(want.Y, 0f, Math.Max(screen.Y - height, 0f));
        menu->SetPosition((short)x, (short)y);
    }

    // In the Players row's right-click menu.
    private void PlayersMenu()
    {
        var radius = config.PlayerRadius;
        if (Sliders.Int("Only within (yalms)##playersmenu", ref radius, 0, 100, "%d", ImGui.GetFontSize() * 11f, out var set, 0))
            (config.PlayerRadius, listedAt) = (radius, 0);
        if (set)
            saveConfig();
        ImGui.TextColored(Theme.Muted, "0 shows everyone around you.");

        if (ImGui.MenuItem("Nearest first", string.Empty, !config.PlayersByName))
        {
            config.PlayersByName = false;
            saveConfig();
        }

        if (ImGui.MenuItem("Alphabetical", string.Empty, config.PlayersByName))
        {
            config.PlayersByName = true;
            saveConfig();
        }

        if (ImGui.MenuItem("Hide blacklisted players", string.Empty, config.HideBlacklisted))
        {
            (config.HideBlacklisted, listedAt, heldPlayers) = (!config.HideBlacklisted, 0, null);
            saveConfig();
        }

        ImGui.Separator();
    }

    // The small menu on a name. The game's own, with whatever plugins add to it, is one of its choices.
    private unsafe void PersonMenu(IPlayerCharacter person, bool mine)
    {
        var window = ImGui.GetWindowPos() - ImGuiHelpers.MainViewport.Pos;
        var wide = ImGui.GetWindowWidth();
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem($"##person{person.GameObjectId}"))
            return;

        using var usual = Fonts.Plain();
        var name = person.Name.TextValue;
        var full = $"{name}@{person.HomeWorld.ValueNullable?.Name.ExtractText()}";
        var thing = (GameObject*)person.Address;
        MenuTitle(name);
        MenuPart("Do");
        if (MenuRow(FontAwesomeIcon.Crosshairs, "Target"))
        {
            var targets = TargetSystem.Instance();
            if (targets != null)
                targets->Target = thing;
        }

        if (!mine && MenuRow(FontAwesomeIcon.Search, "Examine"))
        {
            var inspect = AgentInspect.Instance();
            if (inspect != null)
                inspect->ExamineCharacter(person.EntityId);
        }

        MenuPart("Organise");
        if (MenuRow(FontAwesomeIcon.Copy, "Copy name"))
            ImGui.SetClipboardText(full);
        if (!mine && MenuRow(FontAwesomeIcon.Comment, "Copy a tell to them"))
            ImGui.SetClipboardText($"/tell {full} ");

        MenuPart("Appearance");
        if (MenuRow(FontAwesomeIcon.IdCard, "Adventurer plate"))
        {
            var card = AgentCharaCard.Instance();
            if (card != null)
                card->OpenCharaCard(thing);
        }

        if (MenuRow(FontAwesomeIcon.Bars, "Regular game window") && AgentHUD.Instance() is var hud && hud != null)
        {
            hud->OpenContextMenuFromTarget(thing);
            menuBeside = (window.X, window.X + wide, ImGui.GetMousePos().Y - ImGuiHelpers.MainViewport.Pos.Y, 10);
        }

        // Muting sits at the bottom.
        MuteRows(person, mine);

        usual?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    private void DrawPlayersSection()
    {
        var near = heldPlayers ?? ListedPlayers();
        headerMenu = PlayersMenu;
        // How far the list reaches, beside its name.
        var reach = config.PlayerRadius > 0 ? $"{config.PlayerRadius} yalms" : "any distance";
        var open = Header($"Players \u00b7 {reach} ({near.Count})###players", "players");
        headerMenu = null;
        if (!open)
            return;

        livePlayers.Clear();
        foreach (var player in objectTable.OfType<IPlayerCharacter>())
            livePlayers[player.GameObjectId] = player;

        var order = config.PlayersByName ? 1 : 0;
        ImGui.SetNextItemWidth(-1f);
        if (Chevrons.Combo("##playerorder", ref order, "Nearest first (yalms)\0Alphabetical\0"))
        {
            config.PlayersByName = order == 1;
            saveConfig();
        }

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##playersearch", "Search players...", ref playerSearch, 32);
        Theme.ClearBox(ref playerSearch);
        var wanted = playerSearch.Trim();

        // You, above the rest.
        if (wanted.Length == 0 && objectTable.LocalPlayer is { } self)
            DrawPeople("You", new() { new Nearby(self.GameObjectId, self.Name.TextValue, self.Position, 3) });

        if (near.Count == 0)
        {
            Theme.Wrapped(config.PlayerRadius > 0 ? $"Nobody within {config.PlayerRadius} yalms." : "Nobody around you.", Theme.Muted);
        }

        // Held nearest first, so only names need sorting.
        if (config.PlayersByName)
            near = near.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var all = heldPlayers ?? near;
        if (wanted.Length > 0)
        {
            near = near.Where(p => p.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (near.Count == 0)
                Theme.Wrapped("No name nearby matches that.", Theme.Muted);
        }

        DrawPeople("Friends", near.Where(p => p.Group == 0).ToList());
        DrawPeople("Free Company", near.Where(p => p.Group == 1).ToList());
        // Its heading carries the Pause button, so it shows even with nobody under it.
        DrawPeople("Nearby", near.Where(p => p.Group == 2).ToList(), () =>
        {
            if (Theme.SmallButton(heldPlayers == null ? "Pause##players" : "Resume##players"))
                heldPlayers = heldPlayers == null ? all : null;
        });
    }

    private unsafe void DrawPeople(string title, List<Nearby> people, Action? beside = null)
    {
        if (people.Count == 0 && beside == null)
            return;

        ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentText);
        var open = Chevrons.Tree($"{title} ({people.Count})###people{title}", ImGuiTreeNodeFlags.DefaultOpen);
        ImGui.PopStyleColor();
        if (beside != null)
        {
            ImGui.SameLine();
            beside();
        }

        if (!open)
            return;

        var here = objectTable.LocalPlayer?.Position ?? Vector3.Zero;
        foreach (var person in people)
        {
            // Where they are now, which matters when the list is paused.
            var live = livePlayers.GetValueOrDefault(person.Id);
            var at = live?.Position ?? person.At;
            var mine = person.Group == 3;
            var far = live == null ? "gone" : $"{Vector3.Distance(here, at):0} yalms";
            ImGui.Selectable($"{(mine ? person.Name : $"{person.Name} \u00b7 {far}")}##{person.Id}");
            if (live == null)
                continue;

            if (ImGui.IsItemHovered())
            {
                overlay.Highlight = at;
                Hint.Text("Right-click for options");
            }

            PersonMenu(live, mine);
        }

        ImGui.TreePop();
    }
}
