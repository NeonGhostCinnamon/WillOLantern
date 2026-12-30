using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace MapSidebar;

// The row of buttons above the search box: teleport, tips, settings, the timers, your pixel self, and your own.
public sealed partial class MapSidebarWindow
{
    private static readonly FontAwesomeIcon[] QuickIcons =
    {
        FontAwesomeIcon.Star, FontAwesomeIcon.Heart, FontAwesomeIcon.Home, FontAwesomeIcon.MapMarkerAlt, FontAwesomeIcon.Flag,
        FontAwesomeIcon.Bolt, FontAwesomeIcon.Play, FontAwesomeIcon.Stop, FontAwesomeIcon.Sync, FontAwesomeIcon.Wrench,
        FontAwesomeIcon.Hammer, FontAwesomeIcon.Tshirt, FontAwesomeIcon.ShoppingBag, FontAwesomeIcon.Coins, FontAwesomeIcon.Box,
        FontAwesomeIcon.Book, FontAwesomeIcon.Scroll, FontAwesomeIcon.Users, FontAwesomeIcon.Comment, FontAwesomeIcon.Music,
        FontAwesomeIcon.Camera, FontAwesomeIcon.Fish, FontAwesomeIcon.Leaf, FontAwesomeIcon.Mountain, FontAwesomeIcon.Paw,
        FontAwesomeIcon.Horse, FontAwesomeIcon.Dragon, FontAwesomeIcon.Crown, FontAwesomeIcon.Gem, FontAwesomeIcon.Moon,
    };

    // The button being made; null until the + is pressed.
    private QuickButton? quickNew;

    // The button pressed, and the one being dragged along the bar.
    private string? quickPress;
    private string? quickDrag;

    private void DrawQuickBar(float size)
    {
        var usual = new[] { "jump", "timers", "self", "tips", "cog" }.Concat(config.QuickButtons.Select(b => b.Id)).ToList();
        var order = config.QuickOrder.Where(usual.Contains).Concat(usual).Distinct().ToList();
        var shown = order.Where(k => k == "cog" || !config.HiddenQuick.Contains(k)).ToList();

        // Side by side and centred, going on to another row when the window is too narrow.
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var room = ImGui.GetContentRegionAvail().X;
        var count = shown.Count + (config.QuickAdd ? 1 : 0);
        var across = Math.Max(1, (int)((room + gap) / (size + gap)));
        var at = 0;
        void Next()
        {
            if (at % across != 0)
            {
                ImGui.SameLine();
            }
            else
            {
                var here = Math.Clamp(count - at, 1, across);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0f, MathF.Floor((room - (here * size) - ((here - 1) * gap)) / 2f)));
            }

            at++;
        }

        var spots = new List<(string Key, Vector2 At)>();
        foreach (var key in shown)
        {
            Next();
            var here = ImGui.GetCursorScreenPos();
            spots.Add((key, here));
            if (DrawQuickButton(key, size))
                break;
            if (quickDrag == key)
                ImGui.GetWindowDrawList().AddRect(here - new Vector2(2f), here + new Vector2(size + 2f), ImGui.GetColorU32(Theme.AccentText), 4f, ImDrawFlags.None, 2f);
        }

        DragQuickButtons(order, spots, size);

        if (!config.QuickAdd)
            return;

        Next();
        if (Theme.IconCircle("##quickadd", FontAwesomeIcon.Plus, Theme.Text, size))
        {
            quickNew = new QuickButton { Icon = (int)FontAwesomeIcon.Star };
            ImGui.OpenPopup("##quicknew");
        }

        if (ImGui.IsItemHovered())
            Hint.Text("Add your own button\nRight-click to hide it");
        if (ImGui.BeginPopupContextItem("##hidequickadd"))
        {
            if (ImGui.Selectable("Hide this button"))
            {
                config.QuickAdd = false;
                saveConfig();
            }

            Hint.MenuRow();
            ImGui.EndPopup();
        }
        if (quickNew != null && ImGui.BeginPopup("##quicknew"))
        {
            ImGui.TextColored(Theme.AccentText, "New button");
            QuickFields(quickNew);
            var ready = quickNew.Command.TrimStart().StartsWith('/');
            if (!ready)
                ImGui.TextColored(Theme.Muted, "Give it a command starting with /");
            else if (Theme.Button("Add##quicknewadd"))
            {
                config.QuickButtons.Add(quickNew);
                saveConfig();
                log.Information("[Quickbar] Button added.");
                quickNew = null;
                ImGui.CloseCurrentPopup();
            }

            Hint.MenuRow();
            ImGui.EndPopup();
        }
    }

    // By where the mouse is rather than what ImGui has active: the teleport list opens over its own button.
    private void DragQuickButtons(List<string> order, List<(string Key, Vector2 At)> spots, float size)
    {
        var mouse = ImGui.GetMousePos();
        string? under = null;
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByPopup | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) || quickDrag != null)
            foreach (var (key, spot) in spots)
                if (mouse.X >= spot.X && mouse.Y >= spot.Y && mouse.X < spot.X + size && mouse.Y < spot.Y + size)
                    under = key;

        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            quickPress = under;
        if (quickDrag == null && quickPress != null && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 6f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale))
            quickDrag = quickPress;

        if (quickDrag != null)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (under != null && under != quickDrag)
            {
                var to = order.IndexOf(under);
                order.Remove(quickDrag);
                order.Insert(to, quickDrag);
                config.QuickOrder = order;
            }
        }

        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;

        // Cleared only now, after the buttons were drawn, so letting go of a drag isn't a click.
        if (quickDrag != null)
            saveConfig();
        quickPress = quickDrag = null;
    }

    // One button of the bar. True when the list of your own changed, so the loop over it has to stop.
    private bool DrawQuickButton(string key, float size)
    {
        var free = quickDrag == null;
        switch (key)
        {
            case "jump":
                DrawQuickTeleport(size);
                return false;
            case "tips":
                // With a newer version out, gold rings ripple off the ? until it's installed.
                var newer = settings.Updates?.Newer;
                if (Theme.IconCircle("##welcometoggle", FontAwesomeIcon.Question, Welcome?.IsOpen == true ? Theme.AccentText : Theme.Text, size) && free)
                    Welcome?.Toggle();
                if (newer != null && config.FlashUpdate)
                    Ripple();
                HideMenu("tips");
                if (ImGui.IsItemHovered() && free)
                    Hint.Text(newer != null ? $"Update available: version {newer}" : "Welcome and tips");
                return false;
            case "cog":
                DrawCog(size);
                return false;
            case "timers":
                DrawTimerButton(size);
                HideMenu("timers");
                return false;
            case "self":
                DrawSelfButton(size);
                return false;
        }

        var index = config.QuickButtons.FindIndex(b => b.Id == key);
        return index >= 0 && DrawOwnButton(index, size);
    }

    private void HideQuick(string key)
    {
        config.HiddenQuick.Add(key);
        saveConfig();
        log.Information("[Quickbar] Button hidden: {0}.", key);
    }

    private void HideRow(string key)
    {
        if (!ImGui.Selectable("Hide this button"))
            return;

        HideQuick(key);
        ImGui.CloseCurrentPopup();
    }

    // Right-click on a button with no menu of its own.
    private void HideMenu(string key)
    {
        if (!ImGui.BeginPopupContextItem($"##hidequick{key}"))
            return;

        using var plain = Fonts.Plain();
        HideRow(key);
        ImGui.TextColored(Theme.Muted, "Settings brings it back.");
        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    private bool DrawOwnButton(int index, float size)
    {
        var button = config.QuickButtons[index];
        if (Theme.IconCircle($"##quick{button.Id}", (FontAwesomeIcon)button.Icon, Theme.Text, size) && quickDrag == null)
            RunQuick(button.Command);
        if (ImGui.IsItemHovered() && quickDrag == null)
            Hint.Text($"{(button.Name.Length > 0 ? button.Name : button.Command)}\nRight-click to change it, drag to move it");

        var changed = false;
        if (ImGui.BeginPopupContextItem($"##quickmenu{button.Id}"))
        {
            ImGui.TextColored(Theme.AccentText, "Your button");
            QuickFields(button);
            if (Theme.SmallButton("Remove##quick"))
            {
                config.QuickButtons.RemoveAt(index);
                changed = true;
            }

            ImGui.SameLine();
            if (Theme.SmallButton("Hide##quick"))
            {
                HideQuick(button.Id);
                ImGui.CloseCurrentPopup();
            }

            if (MenuFoot("Puts the icon back as it started; the name and command stay"))
            {
                button.Icon = new QuickButton().Icon;
                saveConfig();
            }

            if (changed)
            {
                saveConfig();
                ImGui.CloseCurrentPopup();
            }

            Hint.MenuRow();
            ImGui.EndPopup();
        }

        return changed;
    }

    private void QuickFields(QuickButton button)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        Looks.BeginPreview();
        Theme.IconCircle("##quickshown", (FontAwesomeIcon)button.Icon, Theme.AccentText, ImGui.GetFrameHeight() * 1.4f);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(button.Name.Length > 0 ? button.Name : "Your button");
        Looks.EndPreview();
        var name = button.Name;
        ImGui.SetNextItemWidth(220f * scale);
        if (ImGui.InputTextWithHint("##quickname", "Name (shown on hover)", ref name, 40))
            button.Name = name;
        if (ImGui.IsItemDeactivatedAfterEdit())
            saveConfig();
        var command = button.Command;
        ImGui.SetNextItemWidth(220f * scale);
        if (ImGui.InputTextWithHint("##quickcommand", "/command", ref command, 180))
            button.Command = command;
        if (ImGui.IsItemDeactivatedAfterEdit())
            saveConfig();

        var size = ImGui.GetFrameHeight();
        for (var i = 0; i < QuickIcons.Length; i++)
        {
            if (i % 6 != 0)
                ImGui.SameLine();
            var picked = button.Icon == (int)QuickIcons[i];
            if (Theme.IconCircle($"##quickicon{i}", QuickIcons[i], picked ? Theme.AccentText : Theme.Text, size))
            {
                button.Icon = (int)QuickIcons[i];
                if (config.QuickButtons.Contains(button))
                    saveConfig();
            }
        }
    }

    // A plugin's command is handed to it; anything else is typed into the game's chat box for you.
    private unsafe void RunQuick(string command)
    {
        command = command.Trim();
        if (!command.StartsWith('/') || Plugin.Commands.ProcessCommand(command))
            return;

        var module = UIModule.Instance();
        if (module == null)
            return;

        var text = Utf8String.FromString(command);
        module->ProcessChatBoxEntry(text);
        text->Dtor(true);
    }

    // The alarm bell: pink while the timers are showing.
    private void DrawTimerButton(float size)
    {
        var showing = config.StripPlace != StripNowhere || config.StripPinned;
        if (Theme.IconCircle("##quicktimers", FontAwesomeIcon.Bell, showing ? Theme.AccentText : Theme.Text, size) && quickDrag == null)
        {
            // Hiding remembers where they were, so the bell puts them back there.
            if (showing && config.StripPlace != StripNowhere)
                config.StripWas = config.StripPlace;
            config.StripPlace = showing ? StripNowhere : config.StripWas;
            config.StripPinned = false;
            saveConfig();
        }

        if (ImGui.IsItemHovered())
            Hint.Text(showing ? "Hide the timers"
                : "Show the timers" + (StripRows().Count == 0 ? " (none are ticked yet: right-click the time)" : string.Empty));
    }

    // Your pixel self on or off; right-click for its options.
    private void DrawSelfButton(float size)
    {
        if (Theme.IconCircle("##quickself", FontAwesomeIcon.Child, config.CardMe ? Theme.AccentText : Theme.Text, size) && quickDrag == null)
        {
            config.CardMe = !config.CardMe;
            saveConfig();
        }

        if (ImGui.IsItemHovered())
            Hint.Text((config.CardMe ? "Hide your pixel self" : "Show your pixel self") + "\nRight-click for its options");
        if (ImGui.BeginPopupContextItem("##quickselfmenu"))
        {
            ImGui.TextColored(Theme.AccentText, "Your pixel self");
            SelfPreview();
            DrawSelfOptions();
            ImGui.Separator();
            HideRow("self");
            if (MenuFoot("Puts your pixel self's choices back as they started"))
                UsualSelf();
            Hint.MenuRow();
            ImGui.EndPopup();
        }
    }
}
