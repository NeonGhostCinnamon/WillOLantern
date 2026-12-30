using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin;

namespace MapSidebar;

// The cogwheel beside a hand-off's button, which opens that plugin's own settings.
public sealed partial class MapSidebarWindow
{
    private static IExposedPlugin? CogPlugin(string plugin) =>
        plugin.Length == 0 ? null : global::MapSidebar.Plugin.PluginInterface.InstalledPlugins
            .Where(p => p.InternalName == plugin).OrderByDescending(p => p.IsLoaded).FirstOrDefault();

    private static float CogSide(float height) => height > 0 ? height : ImGui.GetFrameHeight() + (4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);

    /// <summary>The width for the button before the cogwheel: the rest of the row, less the cogwheel's place.</summary>
    private static float BesideCog(string plugin, float height = 0) => CogPlugin(plugin) == null
        ? ImGui.GetContentRegionAvail().X
        : ImGui.GetContentRegionAvail().X - CogSide(height) - ImGui.GetStyle().ItemSpacing.X;

    /// <summary>Drawn straight after the button. A plugin that's switched off shows it greyed out.</summary>
    private void HandoffCog(string id, string plugin, float height = 0)
    {
        if (CogPlugin(plugin) is not { } found)
            return;

        var side = CogSide(height);
        var usable = found.IsLoaded && (found.HasConfigUi || found.HasMainUi);
        ImGui.SameLine();
        ImGui.BeginDisabled(!usable);
        var clicked = Theme.LinkButton($"##cog{id}", FontAwesomeIcon.Cog, string.Empty, width: side, height: side);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Hint.Text(usable ? $"{found.Name} settings" : found.IsLoaded ? $"{found.Name} has no window to open" : $"Turn {found.Name} on to open its settings");
        if (!clicked || !usable)
            return;

        // Some keep their settings in the main window.
        if (found.HasConfigUi)
            found.OpenConfigUi();
        else
            found.OpenMainUi();
        log.Information("[Handoff] Opened {0}'s settings.", found.InternalName);
    }
}
