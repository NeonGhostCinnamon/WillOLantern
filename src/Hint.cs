using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>
/// Every tooltip, so any of them can be turned off: right-click what shows it, and press the button that appears in the sidebar.
/// Turned-off ones are listed in Settings, to turn back on.
/// </summary>
public static class Hint
{
    private static Configuration? config;
    private static System.Action? save;
    private static IPluginLog? log;

    private static (string Key, string Name)? clicked;
    private static (string Key, string Name) asked;
    private static long askedSince;
    private static bool shownInSidebar;
    private static (string Key, string Name, long At) lastClick;
    private static readonly Dictionary<uint, (string Key, string Name)> inMenu = new();

    public static void Start(Configuration configuration, System.Action saveConfig, IPluginLog logger) =>
        (config, save, log) = (configuration, saveConfig, logger);

    /// <summary>Call before anything is drawn.</summary>
    public static void FrameStart() => clicked = null;

    /// <summary>A plain tooltip for the thing under the mouse.</summary>
    public static void Text(string text, [CallerFilePath] string file = "", [CallerMemberName] string member = "",
        [CallerArgumentExpression(nameof(text))] string written = "")
    {
        // A helper passing a variable on serves many things, so the words tell them apart.
        var key = $"{Path.GetFileNameWithoutExtension(file)}|{member}|{written}{(written.Contains('"') ? string.Empty : $"|{text}")}";
        if (Allow(key, text))
            ImGui.SetTooltip(text);
    }

    /// <summary>For a tooltip built by hand: false when it has been turned off. The caller ends the tooltip.</summary>
    public static bool Begin(string key, string name)
    {
        if (!Allow(key, name))
            return false;

        ImGui.BeginTooltip();
        return true;
    }

    private static bool Allow(string key, string name)
    {
        if (config == null)
            return true;
        // A right-click counts on a hidden one too, so it can be brought back the same way.
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Right))
        {
            clicked = (key, name);
            lastClick = (key, name, Environment.TickCount64);
        }

        return !config.HiddenTips.ContainsKey(key);
    }

    private static bool Hidden(string key) => config?.HiddenTips.ContainsKey(key) == true;

    // Hides it, or brings it back.
    private static void Flip((string Key, string Name) tip)
    {
        if (config == null)
            return;

        var show = config.HiddenTips.Remove(tip.Key);
        if (!show)
            config.HiddenTips[tip.Key] = tip.Name;
        save?.Invoke();
        log?.Information("[Tips] Turned {0}: {1}.", show ? "on" : "off", tip.Key);
    }

    /// <summary>
    /// Call last inside a right-click menu: adds "Hide tooltip" when the right-click that opened it was on something
    /// with one. The sidebar row is then not needed.
    /// </summary>
    public static void MenuRow()
    {
        if (config == null)
            return;

        var menu = ImGui.GetID("##hintrow");
        if (ImGui.IsWindowAppearing())
        {
            if (lastClick.Key != null && Environment.TickCount64 - lastClick.At < 300)
            {
                inMenu[menu] = (lastClick.Key, lastClick.Name);
                clicked = null;
                askedSince = 0;
            }
            else
            {
                inMenu.Remove(menu);
            }
        }

        if (!inMenu.TryGetValue(menu, out var tip))
            return;

        ImGui.Separator();
        if (ImGui.MenuItem(Hidden(tip.Key) ? "Show tooltip" : "Hide tooltip"))
            Flip(tip);
    }

    /// <summary>
    /// The offer to turn off the tooltip that was last right-clicked, as a row in the sidebar, so it covers nothing.
    /// </summary>
    public static void Row()
    {
        Take();
        if (askedSince == 0)
            return;

        shownInSidebar = true;
        Offer();
    }

    /// <summary>
    /// Call after everything is drawn. With the sidebar shut or minimised there is nowhere to put the row, so it
    /// goes in a small window at the bottom of the screen.
    /// </summary>
    public static void Draw()
    {
        if (config == null)
            return;

        Take();
        var inSidebar = shownInSidebar;
        shownInSidebar = false;
        if (askedSince == 0 || inSidebar)
            return;

        using var theme = Theme.Scope();
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(view.Pos + new Vector2(view.Size.X / 2f, view.Size.Y - 120f), ImGuiCond.Always, new Vector2(0.5f, 1f));
        if (ImGui.Begin("##lanternHint", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove))
            Offer();
        ImGui.End();
    }

    // Picks up this frame's right-click, and lets an old offer go.
    private static void Take()
    {
        if (clicked is { } on)
        {
            clicked = null;
            (asked, askedSince) = (on, Environment.TickCount64);
            log?.Information("[Tips] Offering to turn off: {0}.", on.Key);
        }

        if (askedSince != 0 && Environment.TickCount64 - askedSince > 10000)
            askedSince = 0;
    }

    private static void Offer()
    {
        if (config == null)
            return;

        if (Theme.SmallButton(Hidden(asked.Key) ? "Show that tooltip" : "Turn off that tooltip"))
        {
            Flip(asked);
            askedSince = 0;
        }

        ImGui.SameLine();
        if (Theme.SmallButton("Cancel"))
            askedSince = 0;
    }
}
