using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using Action = System.Action;

using FontAwesomeIcon = Dalamud.Interface.FontAwesomeIcon;

namespace MapSidebar;

// This zone's sights, and under the line the tools (hunt bills, hunting log, other zones) and your own tabs.
// A tool's pick in another zone teleports there first.
public sealed partial class MapSidebarWindow
{
    // What to do once a teleport has landed.
    private (uint Zone, Action Run)? errand;
    private string zoneSearch = string.Empty;
    private List<(string What, uint Territory)> zoneFound = new();

    // Fetching bills and walking to their marks stay with automation off.
    private unsafe void GoDo(uint zone, Action run, bool evenManual = false)
    {
        if (Manual && !evenManual)
            return;

        StopAll();
        if (zone == clientState.TerritoryType)
        {
            run();
            return;
        }

        var telepo = Telepo.Instance();
        var sent = telepo != null && dataManager.GetExcelSheet<Aetheryte>()
            .Where(a => a.IsAetheryte && a.Territory.RowId == zone).Any(a => telepo->Teleport(a.RowId, 0));
        if (!sent)
        {
            navStatus = $"Can't teleport to {ZoneName(zone)} from here.";
            return;
        }

        errand = (zone, run);
        travelTimer.Restart();
        arrived.Reset();
        navStatus = $"Teleporting to {ZoneName(zone)}...";
        log.Information("[Move] Teleporting to zone {0} for a job.", zone);
    }

    private void ErrandTick()
    {
        if (errand is not { } job)
            return;

        if (travelTimer.Elapsed > TimeSpan.FromSeconds(90))
        {
            errand = null;
            navStatus = "Didn't get there, so nothing was started.";
        }
        else if (clientState.TerritoryType != job.Zone || !navigation.Ready)
        {
            arrived.Reset();
        }
        else
        {
            arrived.Start();
            if (arrived.Elapsed < TimeSpan.FromSeconds(3))
                return;

            errand = null;
            job.Run();
        }
    }

    // A button that acts here, or teleports first.
    private bool ZoneButton(uint zone, string verb, string id)
    {
        // Without automation there's no button, only something for the text beside it to follow.
        if (!Manual)
            return Theme.SmallButton($"{(zone == clientState.TerritoryType ? verb : $"Teleport & {verb.ToLowerInvariant()}")}##{id}");

        ImGui.Dummy(Vector2.Zero);
        return false;
    }

    // The weather each of the first 80 vistas asks for, in log order, as the community wiki lists it. The game's data only
    // has the hours. F fair or clear, R rain or showers, C clouds, G fog, T thunderstorms, U thunder, L gales,
    // D dust storms, W showers, H heat waves, B blizzards, S blizzards or snow, M gloom.
    private const string VistaWeather =
        "FFRFCFGFCF" + "FFFFCFGRCF" + "FFRFRFLFFF" + "FTFCFRFRRF" + "FFUTFGFFFC" + "FFDFFFWGFH" + "FHFFFCGFGB" + "FFSFFFMFFF";

    private static string[] WeatherNames(char code) => code switch
    {
        'F' => new[] { "Fair Skies", "Clear Skies" },
        'R' => new[] { "Rain", "Showers" },
        'C' => new[] { "Clouds" },
        'G' => new[] { "Fog" },
        'T' => new[] { "Thunderstorms" },
        'U' => new[] { "Thunder" },
        'L' => new[] { "Gales" },
        'D' => new[] { "Dust Storms" },
        'W' => new[] { "Showers" },
        'H' => new[] { "Heat Waves" },
        'B' => new[] { "Blizzards" },
        'S' => new[] { "Blizzards", "Snow" },
        'M' => new[] { "Gloom" },
        _ => Array.Empty<string>(),
    };

    // Under the line: the tools, and your own tabs.
    private void DrawExtraSections()
    {
        if (!DrawToolboxBar())
            return;

        foreach (var section in ExtraOrder().Where(s => !config.HiddenLists.Contains(s) && (config.ShowEmptyLists || HasSomething(s)) && !NothingLeft(s)))
        {
            switch (section)
            {
                case "favourites":
                    if (Header($"Favourites ({config.Favourites.Count})###favs", section))
                    {
                        // The same entries are in the lists above, so these need ids of their own.
                        ImGui.PushID("favs");
                        DrawFavourites();
                        ImGui.PopID();
                    }

                    break;

                case "sets":
                    if (Header($"Saved sets ({config.SavedSets.Count})###sets", section))
                        DrawSavedSets();
                    break;

                case "shopping":
                    if (Header("Shopping list###shop", section))
                        DrawShopping();
                    break;

                case "bills":
                    headerMenu = BillsMenu;
                    var billsOpen = Header($"Hunt bills{BillsOpen()}###bills", section);
                    headerMenu = null;
                    if (billsOpen)
                        DrawBillSection();
                    break;

                case "societies":
                    headerMenu = SocietiesMenu;
                    var societiesOpen = Header($"Allied society quests ({SocietyAllowances()})###societies", section);
                    headerMenu = null;
                    if (societiesOpen)
                        DrawSocietySection();
                    break;

                case "relic":
                    DrawRelicSection();
                    break;

                case "log":
                    if (Header("Hunting log###huntlog", section))
                        DrawLogSection();
                    break;

                case "timers":
                    flashCount = TimerRowWarning();
                    var timersOpen = Header($"Timers{TimerSoon()} ({config.ListTimers.Count + config.Countdowns.Count})###timers", section);
                    flashCount = false;
                    if (timersOpen)
                        DrawTimerSection();
                    break;

                case "fashion":
                    DrawFashionSection();
                    break;

                case "treasure":
                    DrawTreasureRow(section);
                    break;

                case "deliveries":
                    DrawDeliveryRow(section);
                    break;

                case "zones":
                    if (Header("Other zones###otherzones", section))
                        DrawZoneSection();
                    break;

                default:
                    DrawTab(section);
                    break;
            }
        }

        CloseBox();
        DragSection();
    }

    private static readonly Vector4 FlashGold = new(1f, 0.84f, 0.3f, 1f);

    // From 0 to 1 and back, every two and a half seconds.
    private static float FlashNow() => 0.5f - (0.5f * MathF.Cos((float)(ImGui.GetTime() % 2.5 / 2.5 * Math.PI * 2.0)));

    private static void RowWord(string word, Vector4 color)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var size = ImGui.CalcTextSize(word);
        ImGui.GetWindowDrawList().AddText(new Vector2(max.X - size.X - ImGui.GetStyle().FramePadding.X, min.Y + ((max.Y - min.Y - size.Y) / 2f)),
            ImGui.GetColorU32(color), word);
    }

    // Lights the last row up and down, with a word at its right end.
    private static void FlashRow(string word)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, ImGui.GetColorU32(FlashGold with { W = 0.4f * FlashNow() }), ImGui.GetStyle().FrameRounding);
        RowWord(word, FlashGold);
    }

    // Right-click on the bar: what shows in the Toolbox and what flashes.
    private void ToolboxMenu()
    {
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem("##toolboxmenu"))
            return;

        using var plain = Fonts.Plain();
        MenuTitle("Toolbox");
        void Tick(string label, bool value, Action<bool> set)
        {
            if (ImGui.Checkbox(label, ref value))
            {
                set(value);
                saveConfig();
            }
        }

        MenuPart("Rows");
        Tick("Hide finished rows until they're available again", config.HideFinishedTools, v => config.HideFinishedTools = v);
        foreach (var (id, name) in SettingsWindow.SidebarLists)
        {
            if (!ExtraOrder().Contains(id))
                continue;

            Tick($"{name}##tool{id}", !config.HiddenLists.Contains(id), show =>
            {
                if (show)
                    config.HiddenLists.Remove(id);
                else
                    config.HiddenLists.Add(id);
            });
        }

        MenuPart("Flash");
        Tick("New Fashion Report, on this bar", config.FlashToolbox, v => config.FlashToolbox = v);
        Tick("Fashion report count", config.FlashFashion, v => config.FlashFashion = v);
        Tick("Treasure map ready", config.FlashTreasure, v => config.FlashTreasure = v);
        Tick("Custom deliveries left", config.FlashDeliveries, v => config.FlashDeliveries = v);
        ImGui.Separator();
        if (MenuRow(FontAwesomeIcon.Cog, "All list settings"))
            settings.ShowLists();
        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    // The bar that opens and closes the tools. It flashes while closed if there's a new Fashion Report inside.
    private bool DrawToolboxBar()
    {
        ImGui.Dummy(new Vector2(0f, 3f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale));
        ImGui.SetNextItemOpen(config.ToolboxOpen);
        var open = Chevrons.Header("Toolbox###toolbox");
        ToolboxMenu();
        if (open != config.ToolboxOpen)
        {
            config.ToolboxOpen = open;
            saveConfig();
        }

        if (!open && FashionNew && config.FlashToolbox && !config.HiddenLists.Contains("fashion"))
            FlashRow("New fashion report");
        else if (!open && config.FlashTreasure && !config.HiddenLists.Contains("treasure") && MapReady())
            FlashRow("Treasure map ready");
        return open;
    }

    // Not built yet: greyed out, with the expansions it will cover.
    private void DrawRelicSection()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * 0.45f);
        if (Header("Relic (currently in testing)###relic", "relic"))
        {
            ImGui.BeginDisabled();
            foreach (var (expansion, weapons) in new[]
            {
                ("A Realm Reborn", "Zodiac weapons"), ("Heavensward", "Anima weapons"), ("Stormblood", "Eureka weapons"),
                ("Shadowbringers", "Resistance weapons"), ("Endwalker", "Manderville weapons"), ("Dawntrail", "Phantom weapons"),
            })
            {
                if (Chevrons.Tree($"{expansion}: {weapons}###relic{expansion}"))
                    ImGui.TreePop();
            }

            ImGui.EndDisabled();
        }

        ImGui.PopStyleVar();
    }

    // The tools and your tabs in the order you put them.
    private List<string> ExtraOrder()
    {
        var all = new[] { "favourites", "sets", "shopping", "bills", "societies", "log", "fashion", "treasure", "deliveries", "relic", "zones", "timers" }.Concat(config.ExtraTabs.Select(t => $"tab:{t.Id}")).ToList();
        var order = config.ExtraOrder.Where(all.Contains).Concat(all).Distinct().ToList();
        // An order saved before deliveries came: they go under Treasure maps, not at the bottom.
        if (!config.ExtraOrder.Contains("deliveries") && order.Remove("deliveries"))
            order.Insert(order.IndexOf("treasure") + 1, "deliveries");
        return order;
    }

    // In an entry's right-click menu.
    private void DrawTabMenu(List<string> keys)
    {
        // Nowhere to add to without a tab of your own.
        if (config.ExtraTabs.Count == 0 || !MenuSub(FontAwesomeIcon.FolderPlus, "Add to tab"))
            return;

        ExtraTab? chosen = null;
        foreach (var tab in config.ExtraTabs)
        {
            if (ImGui.MenuItem($"{tab.Name}##totab{tab.Id}"))
                chosen = tab;
        }

        if (chosen != null)
        {
            var zone = clientState.TerritoryType;
            foreach (var key in keys)
            {
                if (groupedEntities.TryGetValue(key, out var group) && !chosen.Entries.Any(e => e.Key == key && e.Zone == zone))
                    chosen.Entries.Add(new TabEntry { Key = key, Zone = zone, Name = group[0].Name });
            }

            saveConfig();
        }

        ImGui.EndMenu();
    }

    private void DrawTab(string section)
    {
        var tab = config.ExtraTabs.FirstOrDefault(t => $"tab:{t.Id}" == section);
        if (tab == null)
            return;

        var delete = false;
        headerMenu = () =>
        {
            var name = tab.Name;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
            if (ImGui.InputText("Name##renametab", ref name, 40) && name.Trim().Length > 0)
            {
                tab.Name = name;
                saveConfig();
            }
        };
        headerDanger = () => delete = MenuRow(FontAwesomeIcon.Trash, "Delete tab", danger: true);
        var open = Header($"{tab.Name.Replace("#", string.Empty)} ({tab.Entries.Count})###xtab{tab.Id}", section);
        headerMenu = null;
        headerDanger = null;

        if (delete)
        {
            config.ExtraTabs.Remove(tab);
            saveConfig();
            return;
        }

        if (!open)
            return;

        if (tab.Entries.Count == 0)
            Theme.Wrapped("Empty. Right-click anything in the lists and choose Add to tab.", Theme.Muted);

        TabEntry? gone = null;
        for (var i = 0; i < tab.Entries.Count; i++)
        {
            var entry = tab.Entries[i];
            var kind = entry.Key.Split('|')[0];
            var action = kind == nameof(EntityCategory.Monster) || kind == nameof(EntityCategory.HuntMark) ? TripAction.Farm
                : kind == nameof(EntityCategory.Mining) || kind == nameof(EntityCategory.Botany) ? TripAction.Gather
                : TripAction.Move;
            var verb = action == TripAction.Farm ? "Farm" : action == TripAction.Gather ? "Gather" : "Go";

            if (ZoneButton(entry.Zone, verb, $"tab{tab.Id}.{i}"))
            {
                if (entry.Zone != clientState.TerritoryType)
                    TravelTo(entry.Key, entry.Zone, action);
                else if (!groupedEntities.TryGetValue(entry.Key, out var group))
                    navStatus = $"{entry.Name} isn't listed here right now.";
                else if (action == TripAction.Farm)
                    StartFarm(group);
                else if (action == TripAction.Gather)
                    StartGather(group);
                else
                    MoveTo(group);
            }

            ImGui.SameLine();
            ImGui.TextUnformatted(entry.Zone == clientState.TerritoryType ? entry.Name : $"{entry.Name} \u00b7 {ZoneName(entry.Zone)}");
            ImGui.SameLine();
            if (Theme.SmallButton($"x##untab{tab.Id}.{i}"))
                gone = entry;
        }

        if (gone != null)
        {
            tab.Entries.Remove(gone);
            saveConfig();
        }
    }

    // Farms so many of a monster once you are in its zone.
    private void FarmIn(uint zone, uint monster, int amount)
    {
        var name = dataManager.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>().GetRowOrDefault(monster)?.Singular.ExtractText() ?? "a bill mark";
        if (Offer($"Hunt {name} \u00d7{amount}", () => FarmIn(zone, monster, amount), zone, travels: true))
            return;

        GoDo(zone, () =>
        {
            var monsters = MapDataSource.Load(zone, dataManager, log)
                .Where(e => e.Category == EntityCategory.Monster && e.DataId == monster && e.HasPosition).ToList();
            if (monsters.Count == 0)
            {
                navStatus = "Lantern has no spawn spots for that one there.";
                return;
            }

            huntAmounts[monsters[0].Name] = amount;
            huntDrops.Remove(monsters[0].Name);
            StartFarm(monsters, own: true);
        });
    }

    private void WalkToMark(uint zone, uint monster) => GoDo(zone, () =>
    {
        var monsters = MapDataSource.Load(zone, dataManager, log)
            .Where(e => e.Category == EntityCategory.Monster && e.DataId == monster && e.HasPosition).ToList();
        if (monsters.Count == 0)
            navStatus = "Lantern has no spawn spots for that one there.";
        else
            MoveTo(monsters);
    }, evenManual: true);

    private void TargetRow(string text, string id, uint zone, uint monster, int left)
    {
        if (zone != 0)
        {
            if (Manual)
            {
                if (Theme.SmallButton($"{(zone == clientState.TerritoryType ? "Move to" : "Teleport & move")}##{id}"))
                    WalkToMark(zone, monster);
            }
            else if (ZoneButton(zone, "Farm", id))
            {
                FarmIn(zone, monster, left);
            }

            ImGui.SameLine();
        }

        ImGui.TextUnformatted(text);
    }

    private unsafe void DrawBillSection()
    {
        var hunts = MobHunt.Instance();
        if (hunts == null)
            return;

        DrawBillStatus(hunts);

        // Henchman does bills from start to finish, so with it here the bills are its work.
        var henchman = !Manual && PluginSwitch.Installed("Henchman");
        if (henchman)
        {
            DrawBillCards(hunts);
            if (Theme.LinkButton("##bills", Dalamud.Interface.FontAwesomeIcon.Scroll, "Do ticked bills"))
                DoBillsWithHenchman();
            if (ImGui.IsItemHovered())
                Hint.Text("Henchman picks up and does the bills ticked above.");
            HandoffCog("bills", "Henchman");
            return;
        }

        if (OpenBoards().Count > 0)
        {
            if (Theme.LinkButton("##pickup", Dalamud.Interface.FontAwesomeIcon.Scroll, boards != null ? "Picking up..." : "Pick up bills"))
                PickUpBills();
            if (ImGui.IsItemHovered())
                Hint.Text("Goes to the hunt boards and takes every bill you haven't got. It doesn't fight.");
        }

        var any = false;
        var orders = dataManager.GetSubrowExcelSheet<MobHuntOrder>();
        foreach (var type in dataManager.GetExcelSheet<MobHuntOrderType>())
        {
            var index = (byte)type.RowId;
            if (type.RowId >= 22 || !hunts->IsMarkBillObtained(index))
                continue;

            var row = hunts->GetObtainedHuntOrderRowId(index);
            if (row <= 0 || !orders.TryGetRow((uint)row, out var bill))
                continue;

            var mob = 0;
            foreach (var order in bill)
            {
                var slot = (byte)mob++;
                if (order.Target.ValueNullable is not { } target || target.Name.ValueNullable is not { } monster)
                    continue;

                var have = hunts->GetKillCount(index, slot);
                if (have >= order.NeededKills)
                    continue;

                any = true;
                var zone = target.Map.ValueNullable?.TerritoryType.RowId ?? 0;
                var text = $"{monster.Singular.ExtractText()}  {have}/{order.NeededKills}  \u00b7 {ZoneName(zone)}";
                TargetRow(text, $"bill{index}.{slot}", zone, monster.RowId, order.NeededKills - have);
            }
        }

        if (!any)
            Theme.Wrapped("No unfinished marks on the hunt bills you are holding.", Theme.Muted);
    }

    // Said on the header, so it shows while the list is closed.
    private unsafe string BillsOpen()
    {
        var hunts = MobHunt.Instance();
        if (hunts == null || !clientState.IsLoggedIn)
            return string.Empty;

        var (daily, weekly) = CountBills(hunts);
        var total = daily.Total + weekly.Total;
        var left = total - daily.Done - weekly.Done;
        // Just the number still open, at the end of the row.
        return $" ({(total == 0 ? 0 : left)})";
    }

    // Today's daily bills and this week's elite ones, for the hunt boards you have unlocked.
    private unsafe ((int Total, int Done, int PickUp) Daily, (int Total, int Done, int PickUp) Weekly) CountBills(MobHunt* hunts)
    {
        var orders = dataManager.GetSubrowExcelSheet<MobHuntOrder>();
        var daily = (Total: 0, Done: 0, PickUp: 0);
        var weekly = (Total: 0, Done: 0, PickUp: 0);
        foreach (var type in dataManager.GetExcelSheet<MobHuntOrderType>())
        {
            var index = (byte)type.RowId;
            if (type.RowId >= 22 || !hunts->IsMarkBillUnlocked(index) || hunts->AvailableMarkId[index] == 0)
                continue;

            // Today's bill. Holding an older one, or none, leaves today's still to be picked up unless it's done.
            var today = type.OrderStart.RowId + hunts->AvailableMarkId[index] - 1u;
            var current = hunts->GetAvailableHuntOrderRowId(index) == hunts->GetObtainedHuntOrderRowId(index);
            var holding = hunts->IsMarkBillObtained(index);
            var done = current && orders.TryGetRow(today, out var bill);
            if (done && orders.TryGetRow(today, out var marks))
            {
                foreach (var mark in marks)
                    done &= hunts->GetKillCount(index, (byte)mark.SubrowId) >= mark.NeededKills;
            }

            ref var count = ref daily;
            if (type.Type == 2)
                count = ref weekly;
            count.Total++;
            if (done)
                count.Done++;
            else if (!holding || !current)
                count.PickUp++;
        }

        return (daily, weekly);
    }

    private unsafe void DrawBillStatus(MobHunt* hunts)
    {
        var (daily, weekly) = CountBills(hunts);
        Line("Daily bills", daily);
        Line("Weekly bills", weekly);

        void Line(string what, (int Total, int Done, int PickUp) count)
        {
            if (count.Total == 0)
                return;

            var left = count.Total - count.Done;
            if (left == 0)
                Theme.Wrapped($"{what}: Completed", Theme.Pink);
            else
                Theme.Wrapped($"{what}: {left} to do{(count.PickUp > 0 ? $" ({count.PickUp} to pick up)" : string.Empty)}", Theme.Text);
        }
    }

    private void DoBillsWithHenchman()
    {
        LogBills();
        WithHenchman("/henchman OnYourMark", "your hunt bills");
    }

    // What the game says about each board's bill, for working out why one was passed over.
    private unsafe void LogBills()
    {
        var hunts = MobHunt.Instance();
        if (hunts == null)
            return;

        var orders = dataManager.GetSubrowExcelSheet<MobHuntOrder>();
        foreach (var type in dataManager.GetExcelSheet<MobHuntOrderType>())
        {
            var index = (byte)type.RowId;
            if (type.RowId >= 22)
                continue;

            var offered = hunts->AvailableMarkId[index];
            var kills = new List<string>();
            if (offered > 0 && orders.TryGetRow(type.OrderStart.RowId + offered - 1u, out var marks))
            {
                foreach (var mark in marks)
                    kills.Add($"{hunts->GetKillCount(index, (byte)mark.SubrowId)}/{mark.NeededKills}");
            }

            log.Information("[Hunt] Bill {0} ({1}): unlocked {2}, held {3}, offered {4}, taken {5}, kills {6}", index,
                type.EventItem.ValueNullable?.Name.ExtractText() ?? "?", hunts->IsMarkBillUnlocked(index),
                hunts->IsMarkBillObtained(index), hunts->GetAvailableHuntOrderRowId(index),
                hunts->GetObtainedHuntOrderRowId(index), string.Join(" ", kills));
        }
    }

    // Hands Henchman a job by its command, turning it on first if need be, so Stop ends it too.
    private void WithHenchman(string command, string what)
    {
        if (Manual)
            return;

        log.Information("[Handoff] Henchman is asked: {0}.", command);
        StopAll();
        choices.Enqueue(Handoff.Find(Handoff.Hunting, "henchman") with { Start = command });
        job = (string.Empty, "{monster}", string.Empty, () => navStatus = "Henchman couldn't take that.", new());
        henchmanJob = what;
        TryNext();
    }

    // The step Henchman shows in its own status window, such as the mark it is after and that it is moving. It has no
    // way of being asked, so it is read from the running copy of its task library; empty if that ever changes.
    private string henchmanSaid = string.Empty;

    private static string HenchmanStep(out string why)
    {
        why = "its task library wasn't found";
        try
        {
            foreach (var library in HenchmanLibraries())
            {
                var runner = library.GetType("Underlings.TaskManager.TaskRunner");
                if (runner?.GetField("TaskDescription")?.GetValue(null) is not List<string> steps)
                    continue;

                why = "it is listing no step just now";
                // Henchman writes to the list from its own thread, so it is copied before it's read.
                var now = steps.ToArray();
                if (now.Length > 0)
                    return now.Length == 1 ? now[0] : $"{now[0]} \u00b7 {now[^1]}";
            }
        }
        catch (Exception ex)
        {
            // The list changed under the copy, or Henchman is built differently now.
            why = ex.Message;
        }

        return string.Empty;
    }

    // What Henchman is doing for Lantern, and whether it has been seen at it.
    private string henchmanJob = string.Empty;
    private bool henchmanWorked;
    private DateTime henchmanCheck, henchmanIdle;

    // Keeps the little menu saying what Henchman is on, and says when it is done.
    private void WatchHenchman()
    {
        if (handedPlugin != "Henchman")
        {
            // Stopped, or handed elsewhere; while it is being turned on there's no plugin yet.
            if (loading == null)
                (henchmanJob, henchmanWorked, henchmanIdle) = (string.Empty, false, default);
            return;
        }

        var now = DateTime.UtcNow;
        if (now < henchmanCheck)
            return;
        henchmanCheck = now.AddSeconds(0.5);

        bool busy;
        try
        {
            busy = Plugin.PluginInterface.GetIpcSubscriber<bool>("Henchman.IsBusy").InvokeFunc();
        }
        catch (Exception)
        {
            return;
        }

        var what = henchmanJob.Length > 0 ? henchmanJob : "a hunt";
        if (busy)
        {
            (henchmanWorked, henchmanIdle) = (true, default);
            var step = HenchmanStep(out var why);
            var said = step.Length > 0 ? step : why;
            if (said != henchmanSaid)
                log.Information("[Handoff] Henchman step: {0}", henchmanSaid = said);
            navStatus = step.Length > 0 ? $"Henchman: {step}" : $"Henchman: doing {what}";
            return;
        }

        if (!henchmanWorked)
            return;

        // A few idle seconds in a row, so a gap between two of its steps isn't taken for the end.
        if (henchmanIdle == default)
            henchmanIdle = now;
        if (now - henchmanIdle < TimeSpan.FromSeconds(5))
            return;

        navStatus = $"Henchman finished {what}";
        log.Information("[Handoff] Henchman finished {0}.", what);
        (handedStop, handedPlugin, henchmanJob) = (string.Empty, string.Empty, string.Empty);
        (henchmanWorked, henchmanIdle) = (false, default);
        awaiting = null;
        choices.Clear();
        switcher.ReleaseSoon();
    }

    private unsafe void DrawLogSection()
    {
        // Henchman works through a log rank by itself, so with it here the log is its work.
        if (!Manual && PluginSwitch.Installed("Henchman"))
        {
            if (Theme.LinkButton("##log", Dalamud.Interface.FontAwesomeIcon.Book, "Class log"))
                WithHenchman("/henchman BumpOnALog Class", "your class hunting log");
            if (ImGui.IsItemHovered())
                Hint.Text("Henchman does the current rank of the class you're on.");
            if (Theme.LinkButton("##gclog", Dalamud.Interface.FontAwesomeIcon.Flag, "Grand Company log"))
                WithHenchman("/henchman BumpOnALog GC false", "your Grand Company hunting log");
            if (ImGui.IsItemHovered())
                Hint.Text("Henchman does the current Grand Company rank, without the marks inside duties.");
            return;
        }

        var manager = MonsterNoteManager.Instance();
        var job = objectTable.LocalPlayer?.ClassJob.ValueNullable;
        var note = job?.MonsterNote.RowId ?? uint.MaxValue;
        // A job shares the log of the class it grew from.
        if (manager == null || job == null || note >= manager->RankData.Length)
        {
            Theme.Wrapped("This class has no hunting log.", Theme.Muted);
            return;
        }

        ref var mine = ref manager->RankData[(int)note];
        var sheet = dataManager.GetExcelSheet<MonsterNote>();
        var any = false;
        for (var i = 0; i < 10; i++)
        {
            if (!sheet.TryGetRow((uint)(((note + 1) * 10000) + (mine.Rank * 10) + i + 1), out var page))
                continue;

            for (var k = 0; k < 4; k++)
            {
                if (page.MonsterNoteTarget[k].ValueNullable is not { } target || target.BNpcName.ValueNullable is not { } monster
                    || monster.RowId == 0)
                    continue;

                var have = mine.RankData[i].Counts[k];
                var need = page.Count[k];
                if (have >= need)
                    continue;

                any = true;
                var place = target.PlaceNameZone.FirstOrDefault().ValueNullable?.Name.ExtractText() ?? string.Empty;
                var zone = dataManager.GetExcelSheet<TerritoryType>().FirstOrDefault(t => t.TerritoryIntendedUse.RowId == 1
                    && t.PlaceName.ValueNullable?.Name.ExtractText() == place).RowId;
                TargetRow($"{monster.Singular.ExtractText()}  {have}/{need}  \u00b7 {place}", $"log{i}.{k}", zone, monster.RowId, need - have);
            }
        }

        if (!any)
            Theme.Wrapped("Nothing left on this rank of your hunting log.", Theme.Muted);
    }

    private void DrawZoneSection()
    {
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputTextWithHint("##zonesearch", "Monster, NPC or item, then Enter", ref zoneSearch, 60, ImGuiInputTextFlags.EnterReturnsTrue)
            && zoneSearch.Trim().Length >= 3)
            SearchZones(zoneSearch.Trim());
        if (Theme.ClearBox(ref zoneSearch))
            zoneFound.Clear();

        for (var i = 0; i < zoneFound.Count; i++)
        {
            var (what, zone) = zoneFound[i];
            if (ZoneButton(zone, "Go", $"z{i}"))
                GoDo(zone, () =>
                {
                    var group = MapDataSource.Load(zone, dataManager, log)
                        .Where(e => string.Equals(e.Name, what, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (group.Count == 0)
                        navStatus = "Arrived, but Lantern has no spot for it here.";
                    else
                        MoveTo(group);
                });
            ImGui.SameLine();
            ImGui.TextUnformatted($"{what} \u00b7 {ZoneName(zone)}");
        }
    }

    private void SearchZones(string term)
    {
        var results = new List<(string What, uint Territory)>();
        void Add(string what, uint zone)
        {
            if (results.Count < 60 && dataManager.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row)
                && row.TerritoryIntendedUse.RowId is 0 or 1 && row.PlaceName.RowId != 0 && !results.Contains((what, zone)))
                results.Add((what, zone));
        }

        bool Match(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);

        foreach (var monster in dataManager.GetExcelSheet<BNpcName>().Where(n => Match(n.Singular.ExtractText())).Take(20))
        {
            foreach (var map in MonsterSpawns.MapsOf(new HashSet<uint> { monster.RowId }))
                Add(monster.Singular.ExtractText(), dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>().GetRowOrDefault(map)?.TerritoryType.RowId ?? 0);
        }

        var people = dataManager.GetExcelSheet<ENpcResident>().Where(n => Match(n.Singular.ExtractText())).Take(20)
            .ToDictionary(n => n.RowId, n => n.Singular.ExtractText());
        if (people.Count > 0)
        {
            foreach (var level in dataManager.GetExcelSheet<Level>())
            {
                if (people.TryGetValue(level.Object.RowId, out var who))
                    Add(who, level.Territory.RowId);
            }
        }

        // Every mined, picked or fished item, in every zone it comes from.
        foreach (var (name, places) in Gatherables().Where(g => Match(g.Name)))
        {
            foreach (var place in places)
            {
                if (!results.Contains((name, place.Zone)))
                    results.Add((name, place.Zone));
            }
        }

        zoneFound = results;
        log.Information("[Lists] Other zones: {0} results.", zoneFound.Count);
    }
}
