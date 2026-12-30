using System;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Which skill to use at a node. The game itself says whether one can be used now (level, GP, quest), so anything
// not learned or not affordable is passed over. Chance, attempts and collectability are read from the two windows,
// at the places GatherBuddy Reborn reads them (AutoGather/AtkReaders).
public sealed partial class Gather
{
    // The Miner's skill, then the Botanist's.
    private readonly record struct Skill(uint Mine, uint Cut, int Cost);

    private static readonly Skill Chance5 = new(235, 218, 50), Chance15 = new(237, 220, 100), Chance50 = new(295, 294, 250),
        Bountiful = new(4073, 4087, 100), BountifulTwo = new(272, 273, 100), Another = new(232, 215, 300),
        Yield = new(239, 222, 400), YieldTwo = new(241, 224, 500), Luck = new(4081, 4095, 200), Wise = new(26521, 26522, 0),
        Bounty = new(280, 282, 150), Land = new(4589, 4590, 200),
        Collect = new(240, 815, 0), Scour = new(22182, 22186, 0), Brazen = new(22183, 22187, 0),
        Meticulous = new(22184, 22188, 0), Scrutiny = new(22185, 22189, 200);

    private const uint ScrutinyStatus = 757;
    private const int LuckLevel = 55;

    // What has been used on the node being worked.
    private ulong worked;
    private bool lucked, chanced, yielded, shards;
    private int bountifulAt = -1, collectTries;

    private void NewNode()
    {
        var node = targetManager.Target?.GameObjectId ?? 0;
        if (node == worked)
            return;

        worked = node;
        lucked = chanced = yielded = shards = false;
        bountifulAt = -1;
    }

    private unsafe bool Use(Skill skill)
    {
        var actions = ActionManager.Instance();
        if (actions == null || objectTable.LocalPlayer is not { } player)
            return false;

        var id = player.ClassJob.RowId == Miner ? skill.Mine : skill.Cut;
        if (player.CurrentGp < skill.Cost || actions->GetActionStatus(ActionType.Action, id) != 0
            || !actions->UseAction(ActionType.Action, id))
            return false;

        log.Information("[Gather] Used {0}.", data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(id)?.Name.ExtractText() ?? id.ToString());
        lastClick.Restart();
        return true;
    }

    private static unsafe uint Value(AtkUnitBase* addon, int at) => at < addon->AtkValuesCount ? addon->AtkValues[at].UInt : 0;

    // One byte for each of the first four slots, stored back to front; the rest sit in the next value.
    private static unsafe int ChanceOf(AtkUnitBase* addon, int slot)
    {
        var raw = Value(addon, 1);
        if (raw is 0 or uint.MaxValue)
            raw = Value(addon, 2);
        return slot is < 0 or > 3 ? -1 : (int)((System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(raw) >> (slot * 8)) & 0xFF);
    }

    // True when a skill was used to show a wanted hidden item.
    private unsafe bool Reveal(AtkUnitBase* addon)
    {
        if (!config.GatherSkills || lucked)
            return false;

        // Treasure maps are shown by the same skill as hidden items, as GatherBuddy Reborn has it.
        var wanted = targets.FirstOrDefault(t => !Done(t)
            && (NodeContents.IsHidden(data, t.Item) || TreasureMaps.All.Any(m => m.Map == t.Item))).Item;
        if (wanted == 0 || Enumerable.Range(0, 8).Any(i => Value(addon, 6 + (i * 11)) % 1000000 == wanted) || !NodeHolds(wanted))
            return false;

        if (!Use(Luck))
            return false;

        lucked = true;
        return true;
    }

    private bool NodeHolds(uint item)
    {
        if (targetManager.Target is not { } node
            || data.GetExcelSheet<GatheringPoint>().GetRowOrDefault(node.BaseId) is not { } point)
            return false;

        var gathering = data.GetExcelSheet<GatheringItem>();
        return NodeContents.Rows(data, point.GatheringPointBase.RowId).Any(r => gathering.GetRowOrDefault(r)?.Item.RowId == item);
    }

    // Whether a wanted item missing from this node says nothing: it only turns up sometimes, or has to be revealed.
    private bool MayBeMissing() =>
        targets.Any(t => !Done(t) && (NodeContents.IsChance(data, t.Item)
            || (NodeContents.IsHidden(data, t.Item) && config.GatherSkills && objectTable.LocalPlayer?.Level >= LuckLevel)));

    // True when a skill was used before taking from this slot.
    private unsafe bool Boost(AtkUnitBase* addon, int slot)
    {
        if (!config.GatherSkills || objectTable.LocalPlayer is not { } player)
            return false;

        var item = Value(addon, 6 + (slot * 11)) % 1000000;
        var left = (int)Value(addon, 109);
        var most = (int)Value(addon, 110);
        var chance = ChanceOf(addon, slot);
        // What one take gives now, and whether the item is a rare one (its count can't be raised).
        var each = (int)(Value(addon, 12 + (slot * 11)) & 0xFF);
        var rare = (Value(addon, 98) & (1u << (16 + slot))) != 0;

        // Shards, crystals and clusters have skills of their own, and the others do little for them.
        if (item is >= 2 and <= 19)
        {
            if (shards || (!Use(Land) && !Use(Bounty)))
                return false;

            shards = true;
            return true;
        }

        // Keep the GP for revealing while a hidden item is still to be shown.
        if (!lucked && player.Level >= LuckLevel && targets.Any(t => t.Item == item && NodeContents.IsHidden(data, item)) == false
            && targets.Any(t => !Done(t) && NodeContents.IsHidden(data, t.Item) && NodeHolds(t.Item)))
            return false;

        // A chance short of certain comes first: the smallest boost that makes it sure, or the biggest there is.
        if (!chanced && chance is > 0 and < 100)
        {
            var short_ = 100 - chance;
            if ((short_ <= 5 && Use(Chance5)) || (short_ <= 15 && Use(Chance15)) || Use(Chance50) || Use(Chance15) || Use(Chance5))
            {
                chanced = true;
                return true;
            }
        }

        if (rare || HasEnough(item, left, each))
            return false;

        // More per take, set up while the node is fresh. With the GP for the bigger one some day, it is waited for.
        if (!yielded && left == most)
        {
            if (Use(YieldTwo) || (player.MaxGp < YieldTwo.Cost && Use(Yield)))
            {
                yielded = true;
                return true;
            }

            if (player.Level < 40 && Use(Yield))
            {
                yielded = true;
                return true;
            }
        }

        // Another attempt: free when offered. Paid for late in the node, once every take gives more, so GP has had
        // time to come back and the free one can follow.
        if (left < most && (Use(Wise) || (left <= Math.Min(2, most - 1) && (yielded || each >= 3) && Use(Another))))
            return true;

        // One or more extra on this take. The first kind is only used by those who can't afford better.
        if (bountifulAt != left && (Use(BountifulTwo) || (player.MaxGp < Yield.Cost && Use(Bountiful))))
        {
            bountifulAt = left;
            return true;
        }

        return false;
    }

    // The takes left already bring in what's still asked for, so the GP is better kept.
    private bool HasEnough(uint item, int left, int each)
    {
        var want = targets.FirstOrDefault(t => t.Item == item);
        return want.Item != 0 && each > 0 && want.Amount - (SessionStats.Carried(item) - want.Had) <= left * each;
    }

    // The window for a collectable: raise its collectability to the aim, then take it with what's left.
    private unsafe bool Collectable()
    {
        var pointer = gameGui.GetAddonByName("GatheringMasterpiece");
        if (!config.GatherSkills || pointer.IsNull || !pointer.IsVisible)
        {
            collectTries = 0;
            return false;
        }

        var addon = (AtkUnitBase*)pointer.Address;
        if (!addon->IsReady || objectTable.LocalPlayer is not { } player
            || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.ExecutingGatheringAction]
            || lastClick.ElapsedMilliseconds < 1500)
            return true;

        var item = Value(addon, 2) % 1000000;
        var now = (int)Value(addon, 13);
        var max = (int)Value(addon, 14);
        var left = (int)Value(addon, 62);
        var most = (int)Value(addon, 63);
        var scour = (int)Value(addon, 48);
        var brazenLow = (int)Value(addon, 49);
        var meticulous = (int)Value(addon, 51);
        var top = (int)Value(addon, 67);

        // Nothing filled in yet.
        if (max <= 0 || most <= 0)
            return true;

        // Reduction gives more the higher it is; a collectable's best reward starts at the top mark.
        var reduced = data.GetExcelSheet<Item>().GetRowOrDefault(item)?.AetherialReduce > 0;
        var aim = config.GatherCollectability > 0 ? config.GatherCollectability : reduced || top <= 0 ? max : top;
        aim = Math.Min(aim, max);

        if (++collectTries > 40)
        {
            log.Information("[Gather] The collectable window isn't moving; closing it.");
            addon->Close(true);
            return true;
        }

        if (left < most && Use(Wise))
            return true;

        if (now >= aim || left <= 1)
        {
            if (now >= aim && left < most && Use(Another))
                return true;

            if (!Use(Collect))
                addon->Close(true);
            return true;
        }

        var need = aim - now;
        if (need > meticulous && player.CurrentGp >= Scrutiny.Cost
            && !player.StatusList.Any(s => s.StatusId == ScrutinyStatus) && Use(Scrutiny))
            return true;

        // The one that is sure to get there, preferring Meticulous, which may not cost an attempt.
        var next = meticulous >= need ? Meticulous : scour >= need ? Scour : brazenLow >= need ? Brazen
            : meticulous * (left - 1) >= need ? Meticulous : Scour;
        if (!Use(next) && !Use(Scour) && !Use(Collect))
            addon->Close(true);
        return true;
    }
}
