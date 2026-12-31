using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Buying from gil vendors: go to the vendor, talk, open the shop, buy one of each. It only ever buys the row
// that holds the item asked for, and stops rather than guess.
public sealed partial class MapSidebarWindow
{
    private sealed class Purchase
    {
        public required Queue<(uint Item, int Want)> Items;
        public uint Item;
        public int Want;
        public int Before;
        public Vendor? From;
        public long Since;
        public long Acted;
        public bool Walking;
        public bool Bought;
        public bool Leaving;
        public int Tried;
        public int Got;
    }

    private Purchase? purchase;

    private bool BuyingFashion => purchase != null;

    private void BuyFashion(IReadOnlyCollection<(uint Item, int Want)> items)
    {
        if (Manual || items.Count == 0)
            return;

        stoppedHere = true;
        StopAll();
        purchase = new Purchase { Items = new Queue<(uint Item, int Want)>(items) };
        NextPurchase();
    }

    private void EndPurchase(string why)
    {
        purchase = null;
        navigation.Stop();
        movingGroup = null;
        navStatus = why;
        log.Information("[Lists] Buying: {0}", why);
    }

    private void NextPurchase()
    {
        if (purchase is not { } job)
            return;

        while (job.Items.Count > 0)
        {
            var (item, want) = job.Items.Dequeue();
            var here = objectTable.LocalPlayer?.Position ?? default;
            var from = VendorsOf(item).OrderByDescending(v => v.Territory == clientState.TerritoryType)
                .ThenBy(v => Vector3.DistanceSquared(v.Position, here)).FirstOrDefault();
            if (FashionCount(item) >= want || from == null)
                continue;

            job.Leaving = job.From != null && job.From != from;
            job.Item = item;
            job.Want = want;
            job.From = from;
            job.Since = job.Acted = Environment.TickCount64;
            job.Walking = job.Bought = false;
            job.Tried = 0;
            navStatus = $"Going to {from.Name} for {ItemName(item)}...";
            return;
        }

        EndPurchase($"Bought {job.Got} item{(job.Got == 1 ? string.Empty : "s")}.");
    }

    // Walking and teleporting stop everything else first, which would drop the purchase: it's put back after.
    private void WalkTo(Purchase job)
    {
        var from = job.From!;
        job.Walking = true;
        void Walk() => MoveTo(new List<MapEntity>
        {
            new() { Category = EntityCategory.Npc, Name = from.Name, DataId = 0, World = from.Position },
        });

        if (from.Territory == clientState.TerritoryType)
        {
            Walk();
        }
        else
        {
            GoDo(from.Territory, () =>
            {
                Walk();
                purchase = job;
            });
        }

        purchase = job;
    }

    private unsafe T* Window<T>(string name)
        where T : unmanaged
    {
        var pointer = gameGui.GetAddonByName(name);
        if (pointer.IsNull || !pointer.IsVisible)
            return null;

        return ((AtkUnitBase*)pointer.Address)->IsReady ? (T*)pointer.Address : null;
    }

    private static unsafe void Press(AtkUnitBase* window, bool close, params int[] values)
    {
        var atk = stackalloc AtkValue[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            atk[i].Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int;
            atk[i].Int = values[i];
        }

        window->FireCallback((uint)values.Length, atk, close);
    }

    private unsafe void PurchaseTick()
    {
        if (purchase is not { } job)
            return;

        var now = Environment.TickCount64;
        if (Manual || InDuty || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
        {
            EndPurchase("Buying stopped.");
            return;
        }

        if (now - job.Since > 240_000)
        {
            EndPurchase($"Gave up on {ItemName(job.Item)}: it took too long.");
            return;
        }

        var shop = Window<AtkUnitBase>("Shop");
        if (job.Bought)
        {
            if (FashionCount(job.Item) > job.Before)
            {
                job.Got++;
                if (shop != null)
                    shop->Close(true);
                job.Acted = now;
                NextPurchase();
                return;
            }

            // The game asks "buy it?" for some things; only said yes to straight after our own purchase.
            var sure = Window<AtkUnitBase>("SelectYesno");
            if (sure != null && shop != null && now - job.Acted is > 300 and < 5000)
                Press(sure, true, 0);
            else if (now - job.Acted > 8000)
                EndPurchase($"Couldn't buy {ItemName(job.Item)}: enough gil and bag space?");
            return;
        }

        if (movePaused || now - job.Acted < 700)
            return;

        var from = job.From!;
        if (shop != null)
        {
            var rows = shop->AtkValuesCount > 2 ? (int)shop->AtkValues[2].UInt : 0;
            for (var i = 0; i < rows && 441 + i < shop->AtkValuesCount; i++)
            {
                if (shop->AtkValues[441 + i].UInt != job.Item)
                    continue;

                job.Before = FashionCount(job.Item);
                Press(shop, false, 0, i, Math.Max(job.Want - job.Before, 1));
                job.Bought = true;
                job.Acted = now;
                navStatus = $"Buying {ItemName(job.Item)}...";
                return;
            }

            if (now - job.Acted > 6000)
            {
                // Not in this list: back to the vendor's menu.
                shop->Close(true);
                job.Acted = now;
            }

            return;
        }

        var talk = Window<AtkUnitBase>("Talk");
        var icons = Window<AddonSelectIconString>("SelectIconString");
        var list = Window<AddonSelectString>("SelectString");
        if ((icons != null || list != null) && job.Leaving)
        {
            Press(icons != null ? (AtkUnitBase*)icons : (AtkUnitBase*)list, true, -1);
            job.Acted = now;
            return;
        }

        if (icons != null || list != null)
        {
            // Only an entry named after a shop that sells it is picked. Otherwise it's yours to pick.
            var sellers = dataManager.GetSubrowExcelSheet<GilShopItem>().Where(s => s.Any(slot => slot.Item.RowId == job.Item))
                .Select(s => dataManager.GetExcelSheet<GilShop>().GetRowOrDefault(s.RowId)?.Name.ExtractText() ?? string.Empty)
                .Where(n => n.Length > 0).ToList();
            var menu = icons != null ? &icons->PopupMenu.PopupMenu : &list->PopupMenu.PopupMenu;
            var found = 0;
            for (var i = 0; i < menu->EntryCount; i++)
            {
                var entry = menu->EntryNames[i].ToString();
                if (!sellers.Any(n => entry.Contains(n, StringComparison.OrdinalIgnoreCase)) || found++ < job.Tried)
                    continue;

                Press(icons != null ? (AtkUnitBase*)icons : (AtkUnitBase*)list, true, i);
                job.Tried++;
                job.Acted = now;
                return;
            }

            navStatus = $"Pick the shop that sells {ItemName(job.Item)}.";
            if (now - job.Acted > 30_000)
                EndPurchase($"Couldn't find {ItemName(job.Item)} in {from.Name}'s shops.");
            return;
        }

        if (talk != null)
        {
            var clicked = stackalloc AtkEvent[1];
            *clicked = default;
            clicked->Listener = (AtkEventListener*)talk;
            clicked->Target = (AtkEventTarget*)AtkStage.Instance();
            var data = stackalloc AtkEventData[1];
            *data = default;
            ((AtkEventListener*)talk)->ReceiveEvent(AtkEventType.MouseClick, 0, clicked, data);
            job.Acted = now;
            return;
        }

        job.Leaving = false;
        if (errand != null || travel != null)
            return;

        if (clientState.TerritoryType != from.Territory)
        {
            if (!job.Walking)
                WalkTo(job);
            else
                EndPurchase($"Couldn't get to {from.Name}.");
            return;
        }

        var player = objectTable.LocalPlayer;
        var npc = objectTable.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable
                && string.Equals(o.Name.TextValue, from.Name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => Vector3.DistanceSquared(o.Position, from.Position)).FirstOrDefault();
        if (player != null && npc != null && Vector3.Distance(npc.Position, player.Position) <= 4f)
        {
            navigation.Stop();
            movingGroup = null;
            if (condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted] || now - job.Acted < 2500)
                return;

            TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address, true);
            job.Acted = now;
        }
        else if (!job.Walking || (!navigation.Busy && now - job.Acted > 6000))
        {
            job.Acted = now;
            WalkTo(job);
        }
    }
}
