using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using TargetSystem = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem;

namespace MapSidebar;

// Walks to a mender, picks Repair, and has the game mend what you're wearing.
public sealed class RepairJob
{
    private const float Reach = 4f;
    private static readonly string[] RepairWords = { "Repair", "Réparer", "Reparieren", "修理" };

    private readonly Navigation navigation;
    private readonly IObjectTable objectTable;
    private readonly ICondition condition;
    private readonly IGameGui gameGui;
    private readonly IPluginLog log;

    private Vector3 target;
    private string mender = string.Empty;
    private long started, acted, spoke, mended;
    private int before, closes;

    public RepairJob(Navigation navigation, IObjectTable objectTable, ICondition condition, IGameGui gameGui, IPluginLog log)
    {
        this.navigation = navigation;
        this.objectTable = objectTable;
        this.condition = condition;
        this.gameGui = gameGui;
        this.log = log;
    }

    public bool Active { get; private set; }
    public string Status { get; private set; } = string.Empty;

    /// <summary>The most worn thing you have on, as a percentage.</summary>
    public static unsafe int Lowest()
    {
        var inventory = InventoryManager.Instance();
        var worn = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (worn == null)
            return 100;

        var lowest = 30000;
        for (var i = 0; i < worn->Size; i++)
        {
            var slot = worn->GetInventorySlot(i);
            if (slot != null && slot->ItemId != 0)
                lowest = Math.Min(lowest, slot->Condition);
        }

        return lowest / 300;
    }

    public void Start(IEnumerable<MapEntity> menders)
    {
        var here = objectTable.LocalPlayer?.Position ?? Vector3.Zero;
        var nearest = menders.Where(m => m.HasPosition).OrderBy(m => Vector3.DistanceSquared(m.World, here)).FirstOrDefault();
        if (nearest == null)
        {
            Status = "No mender to walk to here.";
            return;
        }

        if (Lowest() >= 100)
        {
            Status = "Your gear doesn't need repairing.";
            return;
        }

        target = nearest.World;
        mender = nearest.Name;
        Active = true;
        started = Environment.TickCount64;
        acted = spoke = mended = 0;
        closes = 0;
        before = Lowest();
        Status = $"Going to {mender} to repair";
        log.Information("[Repair] Heading to {0}; lowest gear is at {1}%.", mender, before);
    }

    public void Stop()
    {
        if (!Active)
            return;
        Active = false;
        navigation.Stop();
    }

    private void End(string why)
    {
        Stop();
        Status = why;
        log.Information("[Repair] {0}", why);
    }

    private unsafe AtkUnitBase* Window(string name)
    {
        var addon = (AtkUnitBase*)gameGui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible && addon->IsReady ? addon : null;
    }

    public unsafe void Tick()
    {
        if (!Active)
            return;

        var now = Environment.TickCount64;
        if (objectTable.LocalPlayer is not { } player || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.InCombat])
        {
            End("Stopped repairing.");
            return;
        }

        if (now - started > 180000)
        {
            End("Gave up on repairing.");
            return;
        }

        if (now - acted < 700)
            return;

        var repair = Window("Repair");
        if (mended != 0)
        {
            // Give the game a moment, then close up and see whether it worked.
            if (now - mended < 1500)
                return;

            var menu = repair != null ? repair : Window("SelectIconString") != null ? Window("SelectIconString") : Window("SelectString");
            if (menu != null && closes < 6)
            {
                // The window's own way of being closed first; forced shut if it stays.
                if (closes++ < 2)
                    menu->FireCallbackInt(-1);
                else
                    menu->Close(true);
                log.Information("[Repair] Closing a window the mender left open (try {0}).", closes);
                acted = now;
                return;
            }

            var after = Lowest();
            End(after > before || after >= 100 ? "Gear repaired." : "Couldn't repair. Check you have the gil for it.");
            return;
        }

        if (repair != null)
        {
            var manager = RepairManager.Instance();
            if (manager != null)
                manager->RepairEquipped(true);
            log.Information("[Repair] Repair window is open; asked the game to repair what's worn.");
            mended = acted = now;
            Status = "Repairing";
            return;
        }

        // A mender who also trades asks what you're after first. Only answered just after we spoke.
        if (spoke != 0 && now - spoke < 10000 && (Pick("SelectIconString") || Pick("SelectString")))
        {
            acted = now;
            return;
        }

        var npc = objectTable.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && Vector3.Distance(o.Position, target) < 6f)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, target)).FirstOrDefault();
        var goal = npc?.Position ?? target;
        if (Vector3.Distance(player.Position, goal) > Reach)
        {
            if (!navigation.Busy)
            {
                if (navigation.Stuck)
                    End("Got stuck on the way to the mender.");
                else
                    navigation.MoveNear(goal);
            }

            return;
        }

        navigation.Stop();
        if (condition[ConditionFlag.Mounted])
        {
            var actions = ActionManager.Instance();
            if (actions != null)
                actions->UseAction(ActionType.GeneralAction, 23);
            acted = now;
            return;
        }

        if (npc == null || now - spoke < 4000 || condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.Casting])
            return;

        var targets = TargetSystem.Instance();
        if (targets != null)
            targets->InteractWithObject((NativeObject*)npc.Address, true);
        spoke = acted = now;
    }

    // Chooses the menu's repair line, if the menu is up and has one.
    private unsafe bool Pick(string name)
    {
        var addon = Window(name);
        if (addon == null)
            return false;

        var menu = name == "SelectString"
            ? &((AddonSelectString*)addon)->PopupMenu.PopupMenu
            : &((AddonSelectIconString*)addon)->PopupMenu.PopupMenu;
        for (var i = 0; i < menu->EntryCount; i++)
        {
            var entry = menu->EntryNames[i].ToString();
            if (!RepairWords.Any(word => entry.Contains(word, StringComparison.OrdinalIgnoreCase)))
                continue;

            addon->FireCallbackInt(i);
            return true;
        }

        return false;
    }
}

public sealed partial class MapSidebarWindow
{
    private readonly RepairJob repairing;

    // On the right end of the Repairs row, open or closed.
    private void DrawRepairButton(float rowTop, float rowRight)
    {
        if (Manual)
            return;

        var after = ImGui.GetCursorScreenPos();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        // No box of its own inside the row's: just the figure and a hammer, lit when pointed at.
        var lowest = RepairJob.Lowest();
        var percent = $"{lowest}%";
        var glyph = Dalamud.Interface.FontAwesomeIcon.Hammer.ToIconString();
        var high = ImGui.GetFrameHeight();
        var words = ImGui.CalcTextSize(percent);
        float hammer;
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            hammer = ImGui.CalcTextSize(glyph).X;
        var width = words.X + hammer + (18f * scale);
        var from = new Vector2(rowRight - width - (2f * scale), rowTop);
        ImGui.SetCursorScreenPos(from);
        var clicked = ImGui.InvisibleButton("##repairgear", new Vector2(width, high));
        var over = ImGui.IsItemHovered();
        if (over)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var draw = ImGui.GetWindowDrawList();
        var colour = ImGui.GetColorU32(over ? Theme.AccentText : lowest < 50 ? new Vector4(1f, 0.84f, 0.3f, 1f) : Theme.Muted);
        var middle = rowTop + ((high - words.Y) / 2f);
        draw.AddText(new Vector2(from.X + (6f * scale), middle), colour, percent);
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            draw.AddText(new Vector2(from.X + (12f * scale) + words.X, middle), colour, glyph);
        if (clicked)
        {
            StopAll();
            repairing.Start(groupedEntities.Values.SelectMany(g => g).Where(e => e.Category == EntityCategory.Repair).ToList());
            navStatus = repairing.Status;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(lowest < 100
                ? $"Walks to the nearest mender and repairs what you're wearing, for gil"
                : "Repair gear: nothing you're wearing needs it");
        ImGui.SetCursorScreenPos(after);
    }
}
