using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Action = System.Action;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;
using PlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace MapSidebar;

// Clicking a timer takes you to whoever it's about, or to a summoning bell of your choosing.
public sealed partial class MapSidebarWindow
{
    private const uint LimsaLower = 129, LimsaUpper = 128, Gridania = 132, Uldah = 130, Saucer = 144;

    private static readonly string[] BellChoices =
    {
        "The closest one", "Limsa Lominsa", "Gridania", "Ul'dah", "My city's inn", "The one I saved",
    };

    // 1 Maelstrom, 2 Twin Adder, 3 Immortal Flames; 0 with no company.
    private static unsafe int Company() => PlayerState.Instance() is var state && state != null ? state->GrandCompany : 0;

    // Without automation only the ones with a person to walk to.
    private bool GoesSomewhere(string id) => id is "daily" or "jumbo" or "fashion" or "ocean" or "gc"
        || (!Manual && id is "gate" or "fete" or "retainer");

    // A row under the card to the timer it stands for; the card's own rows go by their names.
    private string PlaceFor(string key)
    {
        if (!key.StartsWith("row:", StringComparison.Ordinal))
            return key;

        return Array.IndexOf(TimerNames, key[4..]) switch { 4 => "daily", 5 => "gc", 8 => "ocean", _ => string.Empty };
    }

    // Automation turned off: walking to people and monsters, and nothing else.
    private bool Manual => config.NoAutomation;
    private bool wasManual;

    private void GoToTimer(string id)
    {
        switch (id)
        {
            case "ocean":
                GoToPerson(LimsaLower, "Dryskthota");
                break;
            case "jumbo":
                GoToPerson(Saucer, "Jumbo Cactpot Broker");
                break;
            case "daily":
                GoToPerson(Saucer, "Mini Cactpot Broker");
                break;
            case "fashion":
                GoToPerson(Saucer, "Masked Rose");
                break;
            case "gate":
                GoThere(Saucer, () => { });
                break;
            case "gc" when Company() == 0:
                switcher.Say?.Invoke("You haven't joined a Grand Company.");
                break;
            case "gc":
                GoToPerson(Company() == 1 ? LimsaUpper : Company() == 2 ? Gridania : Uldah, "Personnel Officer");
                break;
            case "fete" when InFirmament():
                switcher.Say?.Invoke("You're already in the Firmament.");
                break;
            case "fete" when Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "Lifestream" && p.IsLoaded):
                StopAll();
                Plugin.Commands.ProcessCommand("/li Firmament");
                break;
            case "fete":
                switcher.Say?.Invoke("The Firmament is reached from Foundation in Ishgard.");
                break;
            case "retainer":
                GoToBell();
                break;
        }
    }

    // Teleports first when needed. Limsa's Upper Decks have no aetheryte, so Lifestream takes you up.
    private void GoThere(uint zone, Action then)
    {
        if (Manual)
        {
            if (clientState.TerritoryType == zone)
                then();
            else
                switcher.Say?.Invoke($"That's in {ZoneName(zone)}. Teleporting is automation, which is off.");
            return;
        }

        if (zone != LimsaUpper || clientState.TerritoryType == zone)
        {
            GoDo(zone, then);
            return;
        }

        StopAll();
        if (!Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "Lifestream" && p.IsLoaded))
        {
            switcher.Say?.Invoke("That's on Limsa's Upper Decks: take the aethernet to the Aftcastle, then click again.");
            return;
        }

        Plugin.Commands.ProcessCommand("/li Aftcastle");
        errand = (zone, then);
        travelTimer.Restart();
        arrived.Reset();
        navStatus = "On the way to Limsa's Upper Decks...";
    }

    private void GoToPerson(uint zone, string englishName)
    {
        var ids = dataManager.GetExcelSheet<ENpcResident>(ClientLanguage.English)
            .Where(n => n.Singular.ExtractText().Equals(englishName, StringComparison.OrdinalIgnoreCase))
            .Select(n => n.RowId).ToHashSet();
        GoThere(zone, () =>
        {
            var found = MapDataSource.Load(zone, dataManager, log).Where(e => e.HasPosition && ids.Contains(e.DataId)
                && e.Category is EntityCategory.Npc or EntityCategory.Vendor or EntityCategory.Repair or EntityCategory.CardPlayer).ToList();
            if (found.Count == 0)
            {
                log.Warning("[Move] Couldn't find {0} in zone {1}.", englishName, zone);
                switcher.Say?.Invoke($"Couldn't find {englishName} here.");
                return;
            }

            WalkTo(englishName, found[0].World);
        });
    }

    private readonly Dictionary<uint, List<Vector3>> bellsIn = new();

    // Summoning bells where the zone's layout puts them.
    private List<Vector3> Bells(uint zone)
    {
        if (bellsIn.TryGetValue(zone, out var known))
            return known;

        var found = new List<Vector3>();
        try
        {
            var ids = dataManager.GetExcelSheet<EObjName>(ClientLanguage.English)
                .Where(n => n.Singular.ExtractText().Equals("summoning bell", StringComparison.OrdinalIgnoreCase))
                .Select(n => n.RowId).ToHashSet();
            var bg = dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone)?.Bg.ExtractText() ?? string.Empty;
            if (bg.Contains('/'))
            {
                foreach (var name in new[] { "planmap", "planevent", "bg" })
                {
                    var file = dataManager.GetFile<LgbFile>($"bg/{bg[..bg.LastIndexOf('/')]}/{name}.lgb");
                    foreach (var placed in file?.Layers.SelectMany(l => l.InstanceObjects) ?? Enumerable.Empty<LayerCommon.InstanceObject>())
                    {
                        if (placed.Object is LayerCommon.EventInstanceObject item && ids.Contains(item.ParentData.BaseId))
                            found.Add(new Vector3(placed.Transform.Translation.X, placed.Transform.Translation.Y, placed.Transform.Translation.Z));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Move] Couldn't read the zone's bells.");
        }

        log.Information("[Move] Zone {0} has {1} summoning bells.", zone, found.Count);
        return bellsIn[zone] = found;
    }

    // The nearest bell here: one you can see, or else one from the layout.
    private Vector3? NearestBell()
    {
        var here = objectTable.LocalPlayer?.Position ?? Vector3.Zero;
        var names = dataManager.GetExcelSheet<EObjName>()
            .Where(n => dataManager.GetExcelSheet<EObjName>(ClientLanguage.English).GetRowOrDefault(n.RowId)?.Singular.ExtractText()
                .Equals("summoning bell", StringComparison.OrdinalIgnoreCase) == true)
            .Select(n => n.RowId).ToHashSet();
        var seen = objectTable.Where(o => o.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && names.Contains(o.BaseId))
            .Select(o => o.Position).ToList();
        var all = seen.Count > 0 ? seen : Bells(clientState.TerritoryType);
        return all.Count == 0 ? null : all.OrderBy(p => Vector3.DistanceSquared(p, here)).First();
    }

    private void GoToBell()
    {
        var choice = Math.Clamp(config.BellChoice, 0, BellChoices.Length - 1);
        var city = choice switch { 1 => LimsaLower, 2 => Gridania, 3 => Uldah, _ => 0u };

        if (choice == 5 && config.BellZone != 0)
        {
            var at = config.BellSpot;
            GoThere(config.BellZone, () => WalkTo("the summoning bell", at));
            return;
        }

        if (choice == 4)
        {
            // Inns are behind their innkeeper; this takes you to the door's keeper.
            var (zone, keeper) = Company() switch { 2 => (Gridania, "Antoinaut"), 3 => (Uldah, "Otopa Pottopa"), _ => (LimsaUpper, "Mytesyn") };
            GoToPerson(zone, keeper);
            return;
        }

        if (city == 0 && NearestBell() is { } near)
        {
            StopAll();
            WalkTo("the summoning bell", near);
            return;
        }

        // None here: the closest one then means your company's city.
        if (city == 0)
            city = Company() switch { 2 => Gridania, 3 => Uldah, _ => LimsaLower };

        GoThere(city, () =>
        {
            if (NearestBell() is { } there)
                WalkTo("the summoning bell", there);
            else
                switcher.Say?.Invoke("Couldn't find a summoning bell here.");
        });
    }

    // In the retainer timer's right-click menu.
    private void DrawBellChoice()
    {
        var choice = Math.Clamp(config.BellChoice, 0, BellChoices.Length - 1);
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
        if (Chevrons.BeginCombo("##bellchoice", BellChoices[choice]))
        {
            for (var i = 0; i < BellChoices.Length; i++)
            {
                if (!ImGui.Selectable(BellChoices[i], i == choice))
                    continue;

                config.BellChoice = i;
                saveConfig();
            }

            ImGui.EndCombo();
        }

        if (choice != 5)
            return;

        if (Theme.SmallButton("Save the bell nearest me##bell") && NearestBell() is { } near)
        {
            (config.BellZone, config.BellSpot) = (clientState.TerritoryType, near);
            saveConfig();
        }

        ImGui.TextColored(Theme.Muted, config.BellZone == 0 ? "None saved yet." : $"Saved in {ZoneName(config.BellZone)}.");
    }
}
