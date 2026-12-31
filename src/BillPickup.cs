using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Fetches the hunt bills from their boards, without fighting anything, so it works with automation off. The boards,
// where they stand, the menu lines and the Accept button follow Henchman (AGPL-3.0, see THIRD-PARTY-NOTICES.md).
public sealed partial class MapSidebarWindow
{
    private sealed class Board
    {
        public required uint Territory;
        public required Vector3 At;
        public required uint Id;
        public required int Expansion;
        public required Queue<(byte Type, uint Line)> Bills;
    }

    private Queue<Board>? boards;
    private long boardSince, boardActed;
    private bool boardTravelled;

    // The menu line of each bill, with the bills in the corrected order (the fifth type comes second).
    private static readonly uint[] BillLineRows = { 1, 2, 5, 6, 7, 8, 12, 13, 14, 15, 18, 19, 20, 21, 24, 25, 26, 27, 30, 31, 32, 33 };

    // Every unlocked bill that isn't done and isn't already held, by the board it comes from.
    private unsafe List<Board> OpenBoards()
    {
        var found = new List<Board>();
        var hunts = MobHunt.Instance();
        var player = PlayerState.Instance();
        var types = dataManager.GetExcelSheet<MobHuntOrderType>().ToList();
        if (hunts == null || player == null || types.Count < 22)
            return found;

        types.Insert(1, types[4]);
        types.RemoveAt(5);
        for (var i = 0; i < BillLineRows.Length; i++)
        {
            var type = types[i];
            var index = (byte)type.RowId;
            if (!hunts->IsMarkBillUnlocked(index) || hunts->IsMarkBillObtained(index) || hunts->AvailableMarkId[index] == 0
                || BillDone(hunts, type))
                continue;

            var expansion = i < 2 ? 0 : 1 + ((i - 2) / 4);
            (uint Territory, Vector3 At, uint Id)? place = expansion switch
            {
                0 => player->GrandCompany switch
                {
                    1 => (128, new Vector3(93.19f, 40.24f, 61.89f), 2004438),
                    2 => (132, new Vector3(-76.34f, -0.50f, 1.44f), 2004439),
                    3 => (130, new Vector3(-150.89f, 4.1f, -93.6f), 2004440),
                    _ => null,
                },
                1 => (418, new Vector3(72.97f, 23.97f, 20.28f), 2005909),
                2 => (628, new Vector3(-30.26f, 0.1f, -43.21f), 2008655),
                3 => (819, new Vector3(-84.60f, 0.20f, -90.72f), 2010340),
                4 => (962, new Vector3(29.58f, -15.65f, 100.22f), 2012236),
                _ => (1185, new Vector3(22.10f, -14.00f, 133.44f), 2014155),
            };
            if (place is not { } at)
                continue;

            var board = found.FirstOrDefault(b => b.Expansion == expansion);
            if (board == null)
                found.Add(board = new Board { Territory = at.Territory, At = at.At, Id = at.Id, Expansion = expansion, Bills = new() });
            board.Bills.Enqueue((index, BillLineRows[i]));
        }

        // The board in this zone first.
        return found.OrderByDescending(b => b.Territory == clientState.TerritoryType).ToList();
    }

    private void PickUpBills()
    {
        var open = OpenBoards();
        StopAll();
        if (open.Count == 0)
        {
            navStatus = "No bills to pick up.";
            return;
        }

        boards = new Queue<Board>(open);
        NextBoard();
        log.Information("[Hunt] Picking up bills from {0} boards.", open.Count);
    }

    private void NextBoard()
    {
        boardSince = Environment.TickCount64;
        boardActed = 0;
        boardTravelled = false;
    }

    private void EndPickUp(string message)
    {
        boards = null;
        navStatus = message;
        navigation.Stop();
        movingGroup = null;
        log.Information("[Hunt] {0}", message);
    }

    private unsafe void BillPickUpTick()
    {
        if (boards == null)
            return;

        if (boards.Count == 0)
        {
            EndPickUp("Picked up your hunt bills.");
            return;
        }

        var now = Environment.TickCount64;
        var board = boards.Peek();
        if (InDuty || condition[ConditionFlag.InCombat])
        {
            EndPickUp("Stopped picking up bills.");
            return;
        }

        if (now - boardSince > 180_000)
        {
            EndPickUp("Gave up on the bills: it took too long.");
            return;
        }

        if (movePaused || now - boardActed < 900 || errand != null || travel != null || condition[ConditionFlag.BetweenAreas])
            return;

        if (clientState.TerritoryType != board.Territory)
        {
            if (boardTravelled)
            {
                EndPickUp($"Couldn't get to {ZoneName(board.Territory)}; go there and press Pick up bills again.");
                return;
            }

            // Travelling stops everything else, so the run is put back afterwards.
            var run = boards;
            GoDo(board.Territory, () => boards = run, evenManual: true);
            var failed = errand == null && clientState.TerritoryType != board.Territory;
            boards = run;
            boardTravelled = true;
            boardActed = now;
            if (failed)
                EndPickUp($"Can't teleport to {ZoneName(board.Territory)}; go there and press Pick up bills again.");
            return;
        }

        var hunts = MobHunt.Instance();
        var sheet = Window<AtkUnitBase>(board.Expansion == 0 ? "Mobhunt" : $"Mobhunt{board.Expansion + 1}");
        if (board.Bills.Count == 0 || hunts == null)
        {
            if (sheet != null)
                sheet->Close(true);
            boards.Dequeue();
            NextBoard();
            return;
        }

        var bill = board.Bills.Peek();
        if (hunts->IsMarkBillObtained(bill.Type))
        {
            if (sheet != null)
                sheet->Close(true);
            board.Bills.Dequeue();
            boardActed = now;
            return;
        }

        if (sheet != null)
        {
            var button = sheet->GetComponentButtonById(21);
            if (button != null && button->IsEnabled)
            {
                Click(sheet, button);
                boardActed = now;
            }

            return;
        }

        var list = Window<AddonSelectString>("SelectString");
        if (list != null)
        {
            var line = dataManager.GetExcelSheet<RawRow>(name: "custom/002/ComDefMobHuntBoard_00202")
                .GetRow(bill.Line).ReadStringColumn(1).ExtractText();
            var menu = &list->PopupMenu.PopupMenu;
            for (var i = 0; i < menu->EntryCount; i++)
            {
                if (!menu->EntryNames[i].ToString().Contains(line, StringComparison.Ordinal))
                    continue;

                Press((AtkUnitBase*)list, true, i);
                boardActed = now;
                return;
            }

            // Not offered here.
            Press((AtkUnitBase*)list, true, -1);
            board.Bills.Dequeue();
            boardActed = now;
            return;
        }

        var player = objectTable.LocalPlayer;
        var thing = objectTable.FirstOrDefault(o => o.ObjectKind == ObjectKind.EventObj && o.BaseId == board.Id && o.IsTargetable);
        if (player != null && thing != null && Vector3.Distance(thing.Position, player.Position) <= 3.5f)
        {
            navigation.Stop();
            movingGroup = null;
            if (condition[ConditionFlag.Mounted])
            {
                var actions = ActionManager.Instance();
                if (actions != null)
                    actions->UseAction(ActionType.GeneralAction, 23);
            }
            else
            {
                TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)thing.Address, true);
            }

            boardActed = now + 1100;
        }
        else if (!navigation.Busy)
        {
            WalkTo("the hunt board", thing?.Position ?? board.At);
            boardActed = now + 2000;
        }
    }

    private static unsafe void Click(AtkUnitBase* window, AtkComponentButton* button)
    {
        var node = button->AtkComponentBase.OwnerNode;
        var clicked = node == null ? null : node->AtkResNode.AtkEventManager.Event;
        if (clicked == null)
            return;

        var data = stackalloc AtkEventData[1];
        *data = default;
        window->ReceiveEvent(clicked->State.EventType, (int)clicked->Param, clicked, data);
    }
}
