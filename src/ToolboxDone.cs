using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace MapSidebar;

// Toolbox rows with nothing left to do, which can be hidden until there is again.
public sealed partial class MapSidebarWindow
{
    private bool NothingLeft(string section)
    {
        if (!config.HideFinishedTools || !clientState.IsLoggedIn)
            return false;

        return section switch
        {
            "societies" => SocietiesDone(),
            "fashion" => FashionDone || !FashionReport.Judging(DateTime.UtcNow).Open,
            "bills" => BillsDone(),
            "treasure" => !MapReady(),
            "deliveries" => DeliveriesLeft() == 0,
            _ => false,
        };
    }

    // No allowances left to accept with, and nothing accepted still waiting to be finished.
    private unsafe bool SocietiesDone()
    {
        var quests = QuestManager.Instance();
        if (quests == null || SocietyAllowances() > 0)
            return false;

        foreach (var daily in quests->DailyQuests)
        {
            if (daily.QuestId != 0 && !daily.IsCompleted)
                return false;
        }

        return true;
    }

    private unsafe bool BillsDone()
    {
        var hunts = MobHunt.Instance();
        if (hunts == null)
            return false;

        var (daily, weekly) = CountBills(hunts);
        return daily.Total + weekly.Total > 0 && daily.Done == daily.Total && weekly.Done == weekly.Total;
    }
}
