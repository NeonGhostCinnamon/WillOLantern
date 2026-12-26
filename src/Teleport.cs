using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Buttons for the game's own teleport, to the aetherytes you're attuned to.
public sealed partial class MapSidebarWindow
{
    private sealed record Jump(uint Id, byte Part, string Name, string Region, uint Zone, uint Cost);

    private List<Jump> jumps = new();
    private long jumpsAt;
    private string jumpSearch = string.Empty;

    // The game's list, with today's prices; asked for afresh every few seconds while the section is open.
    private unsafe void ReadJumps()
    {
        if (Environment.TickCount64 - jumpsAt < 5000 && jumps.Count > 0)
            return;
        jumpsAt = Environment.TickCount64;

        var teleport = Telepo.Instance();
        if (teleport == null || objectTable.LocalPlayer == null)
            return;

        teleport->UpdateAetheryteList();
        var sheet = dataManager.GetExcelSheet<Aetheryte>();
        var found = new List<Jump>();
        foreach (var entry in teleport->TeleportList)
        {
            if (sheet.GetRowOrDefault(entry.AetheryteId) is not { } row || !row.IsAetheryte)
                continue;

            var name = row.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty;
            // Estates share an aetheryte's row and are told apart by ward.
            if (entry.Ward > 0)
                name = $"{name}, ward {entry.Ward}";
            var region = row.Territory.ValueNullable?.PlaceNameRegion.ValueNullable?.Name.ExtractText() ?? string.Empty;
            if (name.Length > 0)
                found.Add(new Jump(entry.AetheryteId, entry.SubIndex, name, region.Length > 0 ? region : "Elsewhere", entry.TerritoryId, entry.GilCost));
        }

        jumps = found;
    }

    private unsafe void TeleportTo(Jump jump)
    {
        if (Manual)
            return;

        StopAll();
        var teleport = Telepo.Instance();
        var sent = teleport != null && teleport->Teleport(jump.Id, jump.Part);
        navStatus = sent ? $"Teleporting to {jump.Name}" : "You can't teleport just now.";
        log.Information("[Teleport] Aetheryte {0}: {1}.", jump.Id, sent ? "asked the game" : "the game said no");
    }

    private void DrawTeleportSection()
    {
        if (Header("Teleport###teleport", "teleport"))
            DrawJumpList();
    }

    // When the mouse was last on the quick teleport button or its menu.
    private double jumpHeld;

    // The button beside the search box: pointing at it opens the same places; moving away closes them.
    private void DrawQuickTeleport(float size)
    {
        if (Manual)
            return;

        var at = ImGui.GetCursorScreenPos();
        var clicked = Theme.IconCircle("##quickjump", FontAwesomeIcon.Question, default, size);
        if ((clicked || ImGui.IsItemHovered()) && quickDrag == null && !ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsPopupOpen("##jumppopup"))
        {
            jumpSearch = string.Empty;
            jumpHeld = ImGui.GetTime();
            ImGui.OpenPopup("##jumppopup");
        }

        Icons.Draw(ImGui.GetWindowDrawList(), at + new System.Numerics.Vector2(size / 2f), size * 0.34f, Icons.Aetheryte,
            ImGui.GetColorU32(CrystalColor), 0, 0f);

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        // Touching the button, so there's no gap to cross on the way in.
        ImGui.SetNextWindowPos(at + new System.Numerics.Vector2(0f, size), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new System.Numerics.Vector2(300f * scale, 0f), new System.Numerics.Vector2(300f * scale, 380f * scale));
        var onButton = ImGui.IsMouseHoveringRect(at, at + new System.Numerics.Vector2(size), false);
        if (!ImGui.BeginPopup("##jumppopup"))
            return;

        // Out of the way while the button is being dragged elsewhere.
        if (quickDrag != null)
            ImGui.CloseCurrentPopup();
        using (Fonts.Plain())
            DrawJumpList();

        // Held open while the mouse is on it, or something in it is being used; a moment's grace for a slip.
        if (onButton || ImGui.IsAnyItemActive()
            || ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            jumpHeld = ImGui.GetTime();
        else if (ImGui.GetTime() - jumpHeld > 0.5 || quickDrag != null)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawJumpList()
    {
        ReadJumps();
        if (jumps.Count == 0)
        {
            Theme.Wrapped("No aetherytes to teleport to yet.", Theme.Muted);
            return;
        }

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputTextWithHint("##jumpsearch", "Find a place...", ref jumpSearch, 64);
        Theme.ClearBox(ref jumpSearch);

        var shown = jumps.Where(j => jumpSearch.Length == 0
            || j.Name.Contains(jumpSearch, StringComparison.OrdinalIgnoreCase)
            || j.Region.Contains(jumpSearch, StringComparison.OrdinalIgnoreCase)).ToList();

        DrawPlaces(shown);
    }

    // Favourites, then this zone, then every other one behind a single heading, by region.
    private void DrawPlaces(List<Jump> shown)
    {
        if (shown.Count == 0)
        {
            Theme.Wrapped("Nothing by that name.", Theme.Muted);
            return;
        }

        var favourites = shown.Where(j => config.TeleportFavourites.Contains(Key(j))).ToList();
        if (favourites.Count > 0)
        {
            ImGui.TextColored(Theme.Muted, "Favourites");
            foreach (var jump in favourites)
                DrawJump(jump, "fav");
        }

        var here = shown.Where(j => j.Zone == clientState.TerritoryType).ToList();
        if (here.Count > 0)
        {
            ImGui.TextColored(Theme.Muted, "This zone");
            foreach (var jump in here)
                DrawJump(jump, "here");
        }

        var others = shown.Where(j => j.Zone != clientState.TerritoryType).ToList();
        if (others.Count == 0)
            return;

        var finding = jumpSearch.Length > 0;
        if (finding)
            ImGui.SetNextItemOpen(true);
        if (!Chevrons.Tree($"Other zones ({others.Count})###jumpothers{(finding ? "find" : string.Empty)}"))
            return;

        foreach (var region in others.GroupBy(j => j.Region))
        {
            if (finding)
                ImGui.SetNextItemOpen(true);
            if (!Chevrons.Tree($"{region.Key} ({region.Count()})###jumps{region.Key}{(finding ? "find" : string.Empty)}"))
                continue;

            foreach (var jump in region)
                DrawJump(jump, "list");
            ImGui.TreePop();
        }

        ImGui.TreePop();
    }

    private static string Key(Jump jump) => $"{jump.Id}-{jump.Part}";

    private void DrawJump(Jump jump, string where)
    {
        // The star stands at the end of the row.
        var star = ImGui.GetFrameHeight();
        var width = ImGui.GetContentRegionAvail().X - star - ImGui.GetStyle().ItemSpacing.X;
        var at = ImGui.GetCursorScreenPos();
        var cost = $"{jump.Cost:N0}g";
        // A soft fill and no border.
        if (ImGui.InvisibleButton($"##jump{where}{jump.Id}-{jump.Part}", new System.Numerics.Vector2(width, ImGui.GetFrameHeight())))
            TeleportTo(jump);
        var over = ImGui.IsItemHovered();
        if (over)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip($"Teleport to {jump.Name} for {jump.Cost:N0} gil");
            // A place in this zone is ringed on the map while it's pointed at.
            if (jump.Zone == clientState.TerritoryType && groupedEntities.Values.SelectMany(g => g)
                    .FirstOrDefault(e => e.Crystal && e.DataId == jump.Id) is { } crystal)
                overlay.Highlight = crystal.World;
        }

        ImGui.GetWindowDrawList().AddRectFilled(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
            ImGui.GetColorU32(Theme.Text with { W = over ? 0.16f : 0.07f }), 5f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);

        // The name on the left and the price on the right, over the button.
        var draw = ImGui.GetWindowDrawList();
        var middle = at.Y + ((ImGui.GetItemRectSize().Y - ImGui.GetTextLineHeight()) / 2f);
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var half = ImGui.GetItemRectSize().Y * 0.38f;
        Icons.Draw(draw, new System.Numerics.Vector2(at.X + (16f * scale), at.Y + (ImGui.GetItemRectSize().Y / 2f)), half,
            Icons.Aetheryte, ImGui.GetColorU32(CrystalColor), 0, 0f);

        var priceAt = at.X + width - ImGui.CalcTextSize(cost).X - (8f * scale);
        draw.AddText(new System.Numerics.Vector2(priceAt, middle), ImGui.GetColorU32(Theme.Muted), cost);
        var name = jump.Name;
        var room = priceAt - at.X - (38f * scale);
        while (name.Length > 1 && ImGui.CalcTextSize(name).X > room)
            name = name[..^1];
        draw.AddText(new System.Numerics.Vector2(at.X + (30f * scale), middle), ImGui.GetColorU32(ImGuiCol.Text), name);

        ImGui.SameLine();
        var kept = config.TeleportFavourites.Contains(Key(jump));
        if (Theme.IconCircle($"##star{where}{Key(jump)}", FontAwesomeIcon.Star, kept ? new System.Numerics.Vector4(1f, 0.84f, 0.3f, 1f) : Theme.Muted with { W = 0.35f }, star, false))
        {
            if (!config.TeleportFavourites.Remove(Key(jump)))
                config.TeleportFavourites.Add(Key(jump));
            saveConfig();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(kept ? "Remove from favourites" : "Add to favourites");
    }
}
