using System;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// The two buttons at the foot of the menus made of boxes, and what "default" means for each of them.
public sealed partial class MapSidebarWindow
{
    // True when "Reset to default" was clicked. "Close" shuts the menu.
    private static bool MenuFoot(string what)
    {
        ImGui.Separator();
        var reset = Theme.Button("Reset to default##foot");
        if (ImGui.IsItemHovered())
            Hint.Text(what);
        ImGui.SameLine();
        if (Theme.Button("Close##foot"))
            ImGui.CloseCurrentPopup();
        return reset;
    }

    // Puts these settings back to what a fresh install has.
    private void Usual(Func<string, bool> which)
    {
        var fresh = new Configuration();
        var names = typeof(Configuration).GetProperties().Where(p => p.CanWrite && which(p.Name)).ToList();
        foreach (var setting in names)
            setting.SetValue(config, setting.GetValue(fresh));
        saveConfig();
        log.Information("[Menu] Reset to default: {0}.", string.Join(", ", names.Select(p => p.Name)));
    }

    // One part of the sky card: its settings, its own look and wherever it was dragged to.
    private void UsualCardPart(string part)
    {
        var template = Math.Clamp(config.CardTemplate, 0, SkyTemplates.Count - 1);
        config.CardMoves.Remove($"{template}:{part}");
        config.ItemLooks.Remove($"sky.{(part == "where" ? "coords" : part)}");
        switch (part)
        {
            case "time":
                Usual(n => (n.StartsWith("CardTime", StringComparison.Ordinal) && n != nameof(Configuration.CardTimers))
                    || n.StartsWith("CardClock", StringComparison.Ordinal) || n is nameof(Configuration.Card12Hour) or nameof(Configuration.CardSeconds));
                break;
            case "zone":
                Usual(n => n.StartsWith("CardZone", StringComparison.Ordinal));
                break;
            case "where":
                Usual(n => n.StartsWith("CardCoords", StringComparison.Ordinal));
                break;
            default:
                Usual(n => n.StartsWith("CardIcon", StringComparison.Ordinal) || n == nameof(Configuration.CardWeather));
                break;
        }
    }

    // Your pixel self's choices, without hiding or showing it.
    private void UsualSelf()
    {
        foreach (var key in config.CardMoves.Keys.Where(k => k.EndsWith(":me", StringComparison.Ordinal) || k.EndsWith(":mealone", StringComparison.Ordinal)).ToList())
            config.CardMoves.Remove(key);
        Usual(n => n.StartsWith("CardMe", StringComparison.Ordinal) && n != nameof(Configuration.CardMe));
    }

    // One tab of a timer's menu.
    private void UsualTimer(string key, int tab)
    {
        var options = OptionsFor(key);
        var fresh = new TimerOption();
        if (tab == 0)
        {
            (options.WarnAt, options.WarnLook, options.WarnText) = (fresh.WarnAt, fresh.WarnLook, fresh.WarnText);
            (options.WarnColour, options.WarnSpeed, options.WarnRow) = (fresh.WarnColour, fresh.WarnSpeed, fresh.WarnRow);
            (options.WarnTextColour, options.WarnTextSpeed, options.WarnLink) = (fresh.WarnTextColour, fresh.WarnTextSpeed, fresh.WarnLink);
            warnOther.Remove(key);
        }
        else if (tab == 1)
        {
            (options.Before, options.Screen, options.Chat, options.Sound) = (fresh.Before, fresh.Screen, fresh.Chat, fresh.Sound);
        }
        else
        {
            (options.InPanel, options.OnRow, options.OnCard) = (fresh.InPanel, fresh.OnRow, fresh.OnCard);
            config.TimerLabels.Remove(key);
            if (key == "retainer")
                config.BellChoice = new Configuration().BellChoice;
        }

        config.TimerOptions[key] = options;
        if (tab == 1 && !key.StartsWith("row:", StringComparison.Ordinal))
            SetReminds(key, false);
        saveConfig();
        log.Information("[Menu] Reset to default: timer {0}, tab {1}.", key, tab);
    }

    // The Lantern window's menu: 0 the clicked words, 1 all text, 2 the box, 3 where it is, 4 what it shows.
    private void UsualPanel(int tab)
    {
        switch (tab)
        {
            case 0:
                config.PanelStyles.Remove(editing.Key);
                saveConfig();
                break;
            case 1:
                config.PanelStyles.Clear();
                Usual(n => n is nameof(Configuration.StatusFont) or nameof(Configuration.StatusTextSize) or nameof(Configuration.StatusText)
                    or nameof(Configuration.StatusAccent) or nameof(Configuration.TextEdge) or nameof(Configuration.TextEdgeWidth)
                    or nameof(Configuration.TimerEdge) or nameof(Configuration.TimerEdgeWidth));
                break;
            case 2:
                config.ItemLooks.Remove("panel");
                Usual(n => n is nameof(Configuration.StatusBack) or nameof(Configuration.StatusWidth) or nameof(Configuration.PanelEdge)
                    or nameof(Configuration.PanelEdgeWidth));
                break;
            case 3:
                Usual(n => n is nameof(Configuration.StatusCorner) or nameof(Configuration.StatusOffsetX) or nameof(Configuration.StatusOffsetY));
                break;
            default:
                Usual(n => n.StartsWith("PanelShow", StringComparison.Ordinal) || n == nameof(Configuration.StatusExpanded));
                break;
        }
    }
}
