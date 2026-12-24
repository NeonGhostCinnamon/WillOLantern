using System;
using System.IO;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace MapSidebar;

/// <summary>
/// Debug logger for the AreaMap window. Walks the window's node tree (including component children)
/// whenever it changes and writes the result to a file, so the layout can be read without commands:
/// %APPDATA%\XIVLauncher\WillOLantern-debug.log
/// </summary>
public sealed class MapDebugLogger
{
    private const int MaxDepth = 8;
    private const int MaxNodes = 300;

    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "WillOLantern-debug.log");

    private readonly IPluginLog log;
    private string lastSnapshot = string.Empty;

    // Off until asked for with "/lantern debug": the layout changes constantly while the map is dragged.
    public bool Enabled { get; set; }

    public MapDebugLogger(IPluginLog log)
    {
        this.log = log;
        Trim();
    }

    private const long MaxBytes = 5 * 1024 * 1024;
    private const int KeptBytes = 1024 * 1024;

    // Cuts an oversized file down to its newest part.
    private void Trim()
    {
        try
        {
            var file = new FileInfo(FilePath);
            if (!file.Exists || file.Length <= MaxBytes)
                return;

            var newest = new byte[KeptBytes];
            using (var read = file.OpenRead())
            {
                read.Seek(-KeptBytes, SeekOrigin.End);
                read.ReadExactly(newest);
            }

            var was = file.Length;
            File.WriteAllBytes(FilePath, newest);
            log.Information("[Debug] Cut the layout log from {0} to {1} bytes.", was, KeptBytes);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not trim the debug file.");
        }
    }

    public unsafe void Capture(AtkUnitBase* addon)
    {
        if (!Enabled || addon == null)
            return;

        var sb = new StringBuilder();
        sb.AppendLine($"addon pos=({addon->X},{addon->Y}) scaled size=({addon->GetScaledWidth(true)},{addon->GetScaledHeight(true)})");

        var count = 0;
        Walk(addon->RootNode, 0, sb, ref count);

        // Some window parts are not reachable from RootNode; the window's own node list holds them too.
        sb.AppendLine($"uld nodes: {addon->UldManager.NodeListCount}");
        for (var i = 0; i < addon->UldManager.NodeListCount && count < MaxNodes; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null)
                continue;

            count++;
            sb.AppendLine(
                $"uld node id={node->NodeId} type={(int)node->Type} " +
                $"pos=({node->X},{node->Y}) size=({node->Width},{node->Height}) scale=({node->ScaleX},{node->ScaleY})");
        }

        var snapshot = sb.ToString();
        if (snapshot == lastSnapshot)
            return;

        lastSnapshot = snapshot;
        var mouse = ImGui.GetMousePos();
        var entry = $"{DateTime.Now:HH:mm:ss.fff} layout changed (mouse {mouse.X:F0},{mouse.Y:F0}, {count} nodes)\n{snapshot}";

        log.Information("AreaMap layout changed (mouse {0:F0},{1:F0})", mouse.X, mouse.Y);
        WriteFile(entry);
    }

    /// <summary>Appends a line to the debug file. Failures are logged, not thrown, so debugging never breaks the plugin.</summary>
    public void WriteFile(string text)
    {
        try
        {
            File.AppendAllText(FilePath, text + Environment.NewLine);
            Trim();
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not write debug file {0}", FilePath);
        }
    }

    private static unsafe void Walk(AtkResNode* node, int depth, StringBuilder sb, ref int count)
    {
        for (var current = node; current != null && count < MaxNodes; current = current->NextSiblingNode)
        {
            if (depth > MaxDepth)
                return;

            count++;
            sb.AppendLine(
                $"{new string(' ', depth * 2)}node id={current->NodeId} type={(int)current->Type} " +
                $"pos=({current->X},{current->Y}) size=({current->Width},{current->Height}) scale=({current->ScaleX},{current->ScaleY})");

            // Plain nodes hold their children in ChildNode. Components hold theirs in their own node list.
            Walk(current->ChildNode, depth + 1, sb, ref count);
            if ((int)current->Type >= 1000)
                WalkComponent((AtkComponentNode*)current, depth + 1, sb, ref count);
        }
    }

    private static unsafe void WalkComponent(AtkComponentNode* node, int depth, StringBuilder sb, ref int count)
    {
        var uld = node->Component->UldManager;
        for (var i = 0; i < uld.NodeListCount && count < MaxNodes; i++)
        {
            var child = uld.NodeList[i];
            if (child == null)
                continue;

            count++;
            sb.AppendLine(
                $"{new string(' ', depth * 2)}node id={child->NodeId} type={(int)child->Type} " +
                $"pos=({child->X},{child->Y}) size=({child->Width},{child->Height}) scale=({child->ScaleX},{child->ScaleY})");
            if ((int)child->Type >= 1000 && depth < MaxDepth)
                WalkComponent((AtkComponentNode*)child, depth + 1, sb, ref count);
        }
    }
}
