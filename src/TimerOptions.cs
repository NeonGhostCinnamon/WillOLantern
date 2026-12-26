using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace MapSidebar;

// What each timer does: whether and how early it reminds you, how it tells you, and where its countdown shows.
public sealed partial class MapSidebarWindow
{
    public Action<string>? Toast { get; set; }

    private static readonly int[] LeadChoices = { 0, 1, 2, 5, 10, 15, 30 };

    private static string OwnKey(Countdown timer) => $"own:{timer.Name}";

    private string Label(string key, string usual) =>
        config.TimerLabels.TryGetValue(key, out var own) && own.Trim().Length > 0 ? own.Trim() : usual;

    private string UsualName(string key) => key.StartsWith("own:", StringComparison.Ordinal) || key.StartsWith("row:", StringComparison.Ordinal)
        ? key[4..]
        : GameTimers().FirstOrDefault(t => t.Id == key)?.Name ?? key;

    // Type your own wording; empty it to go back to the usual one.
    private void RenameBox(string key)
    {
        var text = config.TimerLabels.GetValueOrDefault(key) ?? string.Empty;
        ImGui.TextColored(Theme.Muted, "Text shown");
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 13f);
        if (ImGui.InputTextWithHint($"##label{key}", UsualName(key), ref text, 40))
        {
            if (text.Length == 0)
                config.TimerLabels.Remove(key);
            else
                config.TimerLabels[key] = text;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
            saveConfig();
        if (Theme.ClearBox(ref text))
        {
            config.TimerLabels.Remove(key);
            saveConfig();
        }
    }

    // Kept only once something is changed; until then these are what applies.
    private TimerOption OptionsFor(string key) => config.TimerOptions.TryGetValue(key, out var known)
        ? known
        : new TimerOption { Before = key == "gate" ? 2 : key.StartsWith("own:", StringComparison.Ordinal) ? 0 : 5 };

    // A game timer reminds you when its bell is on; your own countdowns do unless told not to.
    private bool Reminds(string key) => key.StartsWith("own:", StringComparison.Ordinal)
        ? OptionsFor(key).Remind
        : config.TimerBells.Contains(key);

    private void SetReminds(string key, bool on)
    {
        if (key.StartsWith("own:", StringComparison.Ordinal))
        {
            var options = OptionsFor(key);
            options.Remind = on;
            config.TimerOptions[key] = options;
        }
        else if (on)
        {
            config.TimerBells.Add(key);
        }
        else
        {
            config.TimerBells.Remove(key);
        }

        saveConfig();
    }

    private unsafe void Tell(string key, string text)
    {
        var options = OptionsFor(key);
        if (options.Screen)
            Toast?.Invoke(text);
        if (options.Chat)
            switcher.Say?.Invoke(text);
        if (options.Sound)
            UIGlobals.PlayChatSoundEffect(6);
        log.Information("[Alert] Timer: {0}", text);
    }

    // The right-click menu on a timer. Returns true when you chose to remove it.
    private bool DrawTimerMenu(string key, string name)
    {
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem($"##timermenu{key}"))
            return false;

        using var plain = Fonts.Plain();
        var options = OptionsFor(key);
        var changed = false;

        void Box(string label, bool value, Action<bool> set)
        {
            if (!ImGui.Checkbox(label, ref value))
                return;

            set(value);
            changed = true;
        }

        MenuTitle($"Timer: {name}");
        RenameBox(key);
        ImGui.Spacing();
        var tab = TabRow("timer", "Remind", "Show");
        if (tab == 0)
        {
            var remind = Reminds(key);
            if (ImGui.Checkbox("Remind me", ref remind))
            {
                SetReminds(key, remind);
                options = OptionsFor(key);
            }

            static string Lead(int minutes) => minutes == 0 ? "When it happens" : $"{minutes} min before";
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
            if (Chevrons.BeginCombo("##lead", Lead(options.Before)))
            {
                foreach (var minutes in LeadChoices)
                {
                    if (!ImGui.Selectable(Lead(minutes), minutes == options.Before))
                        continue;

                    options.Before = minutes;
                    changed = true;
                }

                ImGui.EndCombo();
            }

            ImGui.TextColored(Theme.Muted, "Tell me by");
            ImGui.Separator();
            Box("Message on screen", options.Screen, v => options.Screen = v);
            Box("Chat message", options.Chat, v => options.Chat = v);
            Box("Sound", options.Sound, v => options.Sound = v);
        }
        else
        {
            Box("In the Lantern window", options.InPanel, v => options.InPanel = v);
            Box("On the Timers row", options.OnRow, v => options.OnRow = v);
            Box("On the sky card", options.OnCard, v => options.OnCard = v);
        }

        if (changed)
        {
            config.TimerOptions[key] = options;
            saveConfig();
        }

        if (key == "retainer")
            DrawBellChoice();

        ImGui.Separator();
        var remove = ImGui.MenuItem("Remove this timer");
        plain?.Dispose();
        ImGui.EndPopup();
        return remove;
    }

    // Every timer you have, game ones and your own, with how long each has to go.
    private IEnumerable<(string Key, string Name, TimeSpan? Left)> MyTimers() =>
        config.ListTimers
            .Select(id => GameTimers().FirstOrDefault(t => t.Id == id))
            .OfType<GameTimer>()
            .Select(t => (t.Id, Label(t.Id, t.Id == "gate" ? "GATE" : t.Name), t.Next()))
            .Concat(config.Countdowns.Select(c => (OwnKey(c), Label(OwnKey(c), c.Name), (TimeSpan?)TimeSpan.FromSeconds(Math.Max(c.Ends - UnixNow, 0)))));

    private static string Ticking(TimeSpan left) => left.TotalDays >= 1 ? $"{left.Days} d {left.Hours} h"
        : left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}" : $"{left.Minutes}:{left.Seconds:00}";

    private List<(string Name, string Value)> TimersShown(Func<TimerOption, bool> where) =>
        MyTimers().Where(t => where(OptionsFor(t.Key)) && t.Left != null)
            .Select(t => (t.Name, t.Left == TimeSpan.Zero ? "now" : Ticking(t.Left!.Value)))
            .ToList();

    private void DrawPanelTimers()
    {
        foreach (var (name, value) in TimersShown(o => o.InPanel))
            PanelLine($"{name}  {value}", PanelText, "status", "Status line");

        if (config.StripPlace != StripInLantern)
            return;

        var rows = StripRows();
        if (rows.Count == 0)
            return;

        ImGui.BeginGroup();
        for (var i = 0; i < rows.Count; i++)
        {
            PanelLine($"{rows[i].Name}  {rows[i].Value}", config.StripNameColour ?? PanelText, "status", "Status line");
            if (ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
                stripPicked = stripKeys[i];
        }

        ImGui.EndGroup();
        if (ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
            ImGui.OpenPopup("##panelstrip");
        MenuDock.Next();
        if (!ImGui.BeginPopup("##panelstrip"))
            return;

        using var usual = Fonts.Plain();
        DrawStripMenu();
        usual?.Dispose();
        ImGui.EndPopup();
    }
}
