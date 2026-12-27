using System;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace MapSidebar;

// Drinking cordials while gathering. The ids and the GP each gives back are the game's own item descriptions; the
// game says whether one can be drunk now (cooldown and the like).
public sealed partial class Gather
{
    // Most GP first.
    private static readonly (uint Id, int Gp, int GpHq, string Name)[] Cordials =
    {
        (12669, 400, 400, "Hi-Cordial"), (6141, 300, 350, "Cordial"), (16911, 150, 200, "Watered Cordial"),
    };

    private DateTime cordialAsk;

    // True when one was drunk.
    private unsafe bool Drink()
    {
        if (!config.GatherCordials || DateTime.UtcNow < cordialAsk || objectTable.LocalPlayer is not { } player)
            return false;

        cordialAsk = DateTime.UtcNow.AddSeconds(3);
        var missing = (int)player.MaxGp - (int)player.CurrentGp;
        if (missing <= 0 || player.CurrentGp < config.GatherCordialMin || player.CurrentGp > config.GatherCordialMax)
            return false;

        var bags = InventoryManager.Instance();
        var actions = ActionManager.Instance();
        if (bags == null || actions == null)
            return false;

        foreach (var cordial in Cordials)
        {
            if (config.GatherCordialSkip.Contains(cordial.Id))
                continue;

            // Ordinary quality first, keeping the better ones.
            var hq = bags->GetInventoryItemCount(cordial.Id) == 0;
            if (hq && bags->GetInventoryItemCount(cordial.Id, true) == 0)
                continue;

            // None that would give back more than is missing, so nothing is wasted.
            var id = hq ? cordial.Id + 1_000_000 : cordial.Id;
            if ((hq ? cordial.GpHq : cordial.Gp) > missing || actions->GetActionStatus(ActionType.Item, id) != 0)
                continue;

            if (!actions->UseAction(ActionType.Item, id, extraParam: 65535))
                continue;

            log.Information("[Gather] Drank a {0} at {1} of {2} GP.", cordial.Name, player.CurrentGp, player.MaxGp);
            lastClick.Restart();
            return true;
        }

        return false;
    }
}
