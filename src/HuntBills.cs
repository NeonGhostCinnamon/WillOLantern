using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Which hunt bills Henchman runs: its own ticks, shown and changed from here.
public sealed partial class MapSidebarWindow
{
    // The library that came with the Henchman that is running now. After Henchman updates or is switched off and on,
    // the earlier copy stays in memory, and ticks or step lists read from that one are never seen by the live one.
    private static IEnumerable<System.Reflection.Assembly> HenchmanLibraries()
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies();
        foreach (var henchman in loaded.Where(a => a.GetName().Name == "Henchman").Reverse())
        {
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(henchman);
            if (context == null || Unloading(context))
                continue;

            var library = loaded.FirstOrDefault(a => a.GetName().Name == "Underlings"
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(a) == context);
            if (library != null)
                yield return library;
        }
    }

    private static bool Unloading(System.Runtime.Loader.AssemblyLoadContext context) =>
        typeof(System.Runtime.Loader.AssemblyLoadContext).GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(context) is { } state && Convert.ToInt32(state) != 0;

    // Henchman's window and settings for bills, found inside its own copy of its library.
    private static (object Window, object Settings, IDictionary Ticks)? HenchmanBills()
    {
        try
        {
            foreach (var library in HenchmanLibraries())
            {
                var registry = library.GetType("Underlings.Modules.ModuleRegistry");
                if (registry?.GetField("Instances")?.GetValue(null) is not IEnumerable modules)
                    continue;

                foreach (var window in modules.Cast<object>().ToArray())
                {
                    if (window.GetType().Name != "OnYourMarkUI")
                        continue;

                    var settings = window.GetType().GetProperty("Configuration")?.GetValue(window);
                    if (settings?.GetType().GetField("EnableHuntBills")?.GetValue(settings) is IDictionary ticks)
                        return (window, settings, ticks);
                }
            }
        }
        catch (Exception)
        {
            // Henchman is built differently now, or is unloading.
        }

        return null;
    }

    // Sets the ticks and has Henchman save them, as ticking them in its own window does.
    private void TickBills((object Window, object Settings, IDictionary Ticks) henchman, IEnumerable<string> keys, bool on)
    {
        var changed = keys.ToList();
        foreach (var key in changed)
            henchman.Ticks[key] = on;

        for (var type = henchman.Window.GetType(); type != null; type = type.BaseType)
        {
            var save = type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .FirstOrDefault(m => m.Name == "SaveConfig" && m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(bool));
            if (save == null)
                continue;

            try
            {
                save.MakeGenericMethod(henchman.Settings.GetType()).Invoke(henchman.Window, new[] { henchman.Settings, false });
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Handoff] Henchman didn't save the bill ticks.");
            }

            break;
        }

        log.Information("[Handoff] Henchman bills {0}: {1}.", on ? "ticked" : "unticked", string.Join(", ", changed));
        // Once you've picked bills here, the Lantern window keeps them in view until they're done.
        config.BillsInLantern = true;
        saveConfig();
        billsAt = 0;
    }

    // In the Hunt bills row's right-click menu.
    private void BillsMenu()
    {
        if (Manual)
            return;

        MenuPart("Do");
        if (MenuRow(FontAwesomeIcon.Play, "Do available", PluginSwitch.Installed("Henchman")))
            DoAvailableBills();
    }

    // Ticks every unlocked bill that isn't done yet, and hands the lot to Henchman.
    private unsafe void DoAvailableBills()
    {
        if (Manual)
            return;

        var hunts = MobHunt.Instance();
        var types = dataManager.GetExcelSheet<MobHuntOrderType>().ToList();
        if (hunts != null && types.Count >= 5 && HenchmanBills() is { } henchman)
        {
            types.Insert(1, types[4]);
            types.RemoveAt(5);
            var open = henchman.Ticks.Keys.Cast<string>().ToList()
                .Select((key, at) => (Key: key, At: at))
                .Where(k => k.At < types.Count && hunts->IsMarkBillUnlocked((byte)types[k.At].RowId) && !BillDone(hunts, types[k.At]))
                .Select(k => k.Key)
                .ToList();
            if (open.Count == 0)
            {
                switcher.Say?.Invoke("No hunt bills left to do.");
                return;
            }

            TickBills(henchman, open, true);
        }

        // Without a look at its ticks, Henchman goes by what's ticked in its own window.
        DoBillsWithHenchman();
    }

    private List<(string Line, string Expansion, List<string> Keys)> billLines = new();
    private long billsAt;

    // The ticked bills still to do, by expansion; looked up every couple of seconds.
    private unsafe List<(string Line, string Expansion, List<string> Keys)> TickedBills()
    {
        if (!config.BillsInLantern || Environment.TickCount64 - billsAt < 2000)
            return config.BillsInLantern ? billLines : new();

        billsAt = Environment.TickCount64;
        var lines = new List<(string, string, List<string>)>();
        var hunts = MobHunt.Instance();
        var types = dataManager.GetExcelSheet<MobHuntOrderType>().ToList();
        if (hunts != null && types.Count >= 5 && HenchmanBills() is { } henchman)
        {
            types.Insert(1, types[4]);
            types.RemoveAt(5);
            foreach (var expansion in henchman.Ticks.Keys.Cast<string>().Select((key, at) => (Key: key, At: at))
                .Where(k => k.At < types.Count && henchman.Ticks[k.Key] is true && hunts->IsMarkBillUnlocked((byte)types[k.At].RowId))
                .GroupBy(k => k.Key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')))
            {
                var done = expansion.Count(k => BillDone(hunts, types[k.At]));
                if (done < expansion.Count())
                    lines.Add(($"{ShortExpansion(expansion.Key)} \u00b7 {done} of {expansion.Count()} done", ShortExpansion(expansion.Key),
                        expansion.Select(k => k.Key).ToList()));
            }
        }

        return billLines = lines;
    }

    // In the Lantern window, while nothing is running.
    private void DrawPanelBills(List<(string Line, string Expansion, List<string> Keys)> lines)
    {
        PanelLine("Hunt bills ticked", PanelAccent, "status", "Status line");
        var size = ImGui.GetFrameHeight() * 0.8f;
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetWindowContentRegionMax().X - size);
        if (Theme.AccentIcon("##billsoff", FontAwesomeIcon.Times, PanelText, PanelAccent, size))
            UntickAllBills();
        if (ImGui.IsItemHovered())
            Hint.Text("Untick all hunt bills");
        foreach (var (line, expansion, keys) in lines)
        {
            if (Theme.AccentIcon($"##billoff{expansion}", FontAwesomeIcon.Times, PanelText, PanelAccent, size)
                && HenchmanBills() is { } henchman)
                TickBills(henchman, keys, false);
            if (ImGui.IsItemHovered())
                Hint.Text($"Untick {expansion}");
            ImGui.SameLine();
            PanelLine(line, PanelText, "status", "Status line");
        }

        var bills = Theme.LinkButton("##panelbills", FontAwesomeIcon.Scroll, "Do ticked bills", width: BesideCog("Henchman"));
        Tip("Have Henchman hunt the ticked bills.");
        HandoffCog("panelbills", "Henchman");
        if (bills)
            DoBillsWithHenchman();
    }

    private void UntickAllBills()
    {
        if (HenchmanBills() is { } all)
            TickBills(all, all.Ticks.Keys.Cast<string>().ToList(), false);
    }

    private static string ShortExpansion(string name) => name switch
    {
        "A Realm Reborn" => "ARR",
        "Heavensward" => "HW",
        "Stormblood" => "SB",
        "Shadowbringers" => "ShB",
        "Endwalker" => "EW",
        "Dawntrail" => "DT",
        _ => name,
    };

    // A card per expansion with how far along it is. Click one to tick or skip it, right-click for single bills.
    private unsafe void DrawBillCards(MobHunt* hunts)
    {
        if (HenchmanBills() is not { } henchman)
        {
            ImGui.TextDisabled("Open Henchman once to pick bills here.");
            return;
        }

        // Henchman lists its bills in the game's order, except that the fifth comes second.
        var types = dataManager.GetExcelSheet<MobHuntOrderType>().ToList();
        if (types.Count < 5)
            return;
        types.Insert(1, types[4]);
        types.RemoveAt(5);

        var keys = henchman.Ticks.Keys.Cast<string>().ToList();
        foreach (var expansion in keys.Select((key, at) => (Key: key, At: at)).Where(k => k.At < types.Count)
            .GroupBy(k => k.Key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')))
        {
            var open = expansion.Where(k => hunts->IsMarkBillUnlocked((byte)types[k.At].RowId)).ToList();
            if (open.Count == 0)
                continue;

            var ticked = open.Where(k => henchman.Ticks[k.Key] is true).ToList();
            var done = ticked.Count(k => BillDone(hunts, types[k.At]));
            var finished = open.All(k => BillDone(hunts, types[k.At]));
            var skipped = !finished && ticked.Count == 0;

            var said = finished || (!skipped && done == ticked.Count) ? "done" : skipped ? "skipped" : $"{done} of {ticked.Count}";
            var share = finished ? 1f : skipped ? 0f : done / (float)ticked.Count;
            if (BillCard($"##billcard{expansion.Key}", ShortExpansion(expansion.Key), said, share, said == "done", skipped))
                TickBills(henchman, open.Select(k => k.Key), ticked.Count == 0);
            if (ImGui.IsItemHovered())
                Hint.Text($"{expansion.Key}\nClick to {(ticked.Count == 0 ? "do" : "skip")} its bills\nRight-click to pick single bills");

            MenuDock.Next();
            if (ImGui.BeginPopupContextItem($"##billpick{expansion.Key}"))
            {
                ImGui.TextColored(Theme.AccentText, expansion.Key);
                var number = 0;
                foreach (var (key, at) in open)
                {
                    var type = types[at];
                    number++;
                    var name = type.EventItem.ValueNullable?.Name.ExtractText() ?? $"Bill {number}";
                    var state = BillDone(hunts, type) ? "done" : hunts->IsMarkBillObtained((byte)type.RowId) ? "in hand" : "to pick up";
                    var on = henchman.Ticks[key] is true;
                    if (ImGui.Checkbox($"{name} ({(type.Type == 2 ? "weekly, " : string.Empty)}{state})##bill{key}", ref on))
                        TickBills(henchman, new[] { key }, on);
                }

                Hint.MenuRow();
                ImGui.EndPopup();
            }
        }
    }

    // One card: the name on the left, where it stands on the right, and a bar along the bottom while there's work.
    private static bool BillCard(string id, string name, string said, float share, bool done, bool skipped)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var line = ImGui.GetFontSize();
        var working = !done && !skipped;
        var size = new System.Numerics.Vector2(ImGui.GetContentRegionAvail().X, line + ((working ? 12f : 8f) * scale));
        var from = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();

        var accent = done ? Theme.Green : skipped ? Theme.Muted : Theme.AccentText;
        var draw = ImGui.GetWindowDrawList();
        var to = from + size;
        var round = 5f * scale;
        draw.AddRectFilled(from, to, ImGui.GetColorU32(accent with { W = hovered ? 0.30f : skipped ? 0.06f : 0.17f }), round);
        draw.AddRect(from, to, ImGui.GetColorU32(accent with { W = hovered ? 1f : 0.6f }), round, ImDrawFlags.None, scale);

        var pad = 8f * scale;
        var top = from.Y + (3f * scale);
        var ink = ImGui.GetColorU32(skipped ? Theme.Muted : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
        draw.AddText(new System.Numerics.Vector2(from.X + pad, top), ink, name);
        var right = to.X - pad - ImGui.CalcTextSize(said).X;
        draw.AddText(new System.Numerics.Vector2(right, top), done ? ImGui.GetColorU32(Theme.Green) : ink, said);
        if (done)
        {
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                var tick = FontAwesomeIcon.Check.ToIconString();
                draw.AddText(new System.Numerics.Vector2(right - ImGui.CalcTextSize(tick).X - (5f * scale), top), ImGui.GetColorU32(Theme.Green), tick);
            }
        }

        if (working)
        {
            var bar = new System.Numerics.Vector2(from.X + pad, to.Y - (6f * scale));
            var end = new System.Numerics.Vector2(to.X - pad, to.Y - (3f * scale));
            draw.AddRectFilled(bar, end, ImGui.GetColorU32(Theme.Muted with { W = 0.3f }), 2f * scale);
            if (share > 0f)
                draw.AddRectFilled(bar, new System.Numerics.Vector2(bar.X + ((end.X - bar.X) * share), end.Y), ImGui.GetColorU32(accent), 2f * scale);
        }

        return clicked;
    }

    // Today's (or this week's) bill, taken and every mark on it killed.
    private unsafe bool BillDone(MobHunt* hunts, MobHuntOrderType type)
    {
        var index = (byte)type.RowId;
        var offered = hunts->AvailableMarkId[index];
        if (offered == 0 || hunts->GetAvailableHuntOrderRowId(index) != hunts->GetObtainedHuntOrderRowId(index))
            return false;

        if (!dataManager.GetSubrowExcelSheet<MobHuntOrder>().TryGetRow(type.OrderStart.RowId + offered - 1u, out var marks))
            return false;

        foreach (var mark in marks)
        {
            if (hunts->GetKillCount(index, (byte)mark.SubrowId) < mark.NeededKills)
                return false;
        }

        return true;
    }
}
