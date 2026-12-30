using System;
using System.Linq;
using System.Reflection;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Henchman's "Discard old Hunt Bills" throws away every bill you hold, today's too. Before it is handed your bills,
// that is switched off while you hold one that is still good.
public sealed partial class MapSidebarWindow
{
    private bool discardHeldOff;

    // A bill in your bags that is today's (or this week's) and has marks left.
    private unsafe bool HoldingTodaysBill()
    {
        var hunts = MobHunt.Instance();
        if (hunts == null)
            return false;

        foreach (var type in dataManager.GetExcelSheet<MobHuntOrderType>())
        {
            var index = (byte)type.RowId;
            if (type.RowId < 22 && hunts->IsMarkBillObtained(index) && !BillDone(hunts, type)
                && hunts->GetAvailableHuntOrderRowId(index) == hunts->GetObtainedHuntOrderRowId(index))
                return true;
        }

        return false;
    }

    private void KeepTodaysBills()
    {
        try
        {
            foreach (var library in HenchmanLibraries())
            {
                // The setting lives in Henchman itself, which sits beside the library.
                var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(library);
                var henchman = context?.Assemblies.FirstOrDefault(a => a.GetName().Name == "Henchman");
                var settings = henchman?.GetType("Henchman.Henchman")
                    ?.GetProperty("C", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null);
                var discard = settings?.GetType().GetField("DiscardOldBills");
                if (discard?.GetValue(settings) is not bool on)
                    continue;

                var keep = HoldingTodaysBill();
                if (keep && on)
                {
                    discard.SetValue(settings, false);
                    discardHeldOff = true;
                    log.Information("[Handoff] Henchman's discard of old bills is off: today's are held.");
                    switcher.Say?.Invoke("Turned off Henchman's \"Discard old Hunt Bills\" so today's bills are kept.");
                }
                else if (!keep && discardHeldOff)
                {
                    discard.SetValue(settings, true);
                    discardHeldOff = false;
                    log.Information("[Handoff] Henchman's discard of old bills is back on.");
                }

                return;
            }

            log.Warning("[Handoff] Couldn't see Henchman's discard setting.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Handoff] Couldn't check Henchman's discard setting.");
        }
    }
}
