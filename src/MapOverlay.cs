using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// Draws dots for the selected entries on top of the world map. It only reads the game's map window:
/// nothing is added to, cleared from or reopened in the game's own map markers.
/// </summary>
public sealed class MapOverlay
{
    /// <summary>A name starting with this isn't written; what follows only keeps different entries apart.</summary>
    public const string NoName = "\u0001";

    /// <summary>How a mark's name is written.</summary>
    public readonly record struct NameStyle(Vector4 Color, Vector4 Border, float Width);

    private readonly IGameGui gameGui;
    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly IDataManager dataManager;
    private readonly MapDebugLogger debugLogger;
    private string lastLayout = string.Empty;

    public MapOverlay(IGameGui gameGui, IObjectTable objectTable, IClientState clientState, IDataManager dataManager, MapDebugLogger debugLogger)
    {
        this.gameGui = gameGui;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.dataManager = dataManager;
        this.debugLogger = debugLogger;
    }

    /// <summary>Where the map picture itself is on screen, inside the game's map window.</summary>
    public unsafe (Vector2 Min, Vector2 Max)? ViewRect()
    {
        var addon = (AddonAreaMap*)gameGui.GetAddonByName<AtkUnitBase>("AreaMap");
        if (addon == null || addon->ComponentMap == null)
            return null;

        var view = (AtkResNode*)addon->ComponentMap->AtkComponentBase.OwnerNode;
        if (view == null)
            return null;

        // The node's scale includes the window's own.
        var min = ImGui.GetMainViewport().Pos + new Vector2(view->ScreenX, view->ScreenY);
        return (min, min + new Vector2(view->Width * view->Transform.M11, view->Height * view->Transform.M22));
    }

    /// <summary>A spot to ring for one frame, such as the aetheryte being pointed at in the teleport list.</summary>
    public Vector3? Highlight { get; set; }

    /// <summary>The settings the respawn rings are drawn by.</summary>
    public Configuration? Looks { get; set; }

    /// <summary>The places of whatever is pointed at in a list, ringed for one frame, ticked or not.</summary>
    public List<Vector3> Pointed { get; } = new();

    public unsafe void Draw(IReadOnlyList<(Vector3 World, Vector4 Color, string Name, float Radius, Vector2 Size, Vector4 Border, float BorderWidth, string Icon, MapOverlay.NameStyle Text)> points, IReadOnlyDictionary<Vector3, (TimeSpan Left, TimeSpan Total)> dead, bool showZones, bool rings, IReadOnlyList<Vector3> route)
    {
        var addon = (AddonAreaMap*)gameGui.GetAddonByName<AtkUnitBase>("AreaMap");
        var agent = AgentMap.Instance();
        if (addon == null || agent == null || addon->ComponentMap == null)
            return;

        var component = addon->ComponentMap;
        var image = (AtkResNode*)component->BaseMapImage;
        var view = (AtkResNode*)component->AtkComponentBase.OwnerNode;
        if (image == null || view == null)
            return;

        // The entries belong to the current territory; don't draw them while another map is being viewed.
        var territory = dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(clientState.TerritoryType);
        if (territory?.Map.ValueNullable is not { } map || agent->SelectedMapId != map.RowId)
            return;

        var origin = ImGui.GetMainViewport().Pos;
        var scale = map.SizeFactor / 100f;

        // The map image node stays still when panning; the game moves the markers on it instead. So place each
        // dot relative to the player arrow: the distance in 2048px map texture units, times the current zoom.
        var player = objectTable.LocalPlayer;
        var cone = (AtkResNode*)component->PlayerCone;
        if (player == null || cone == null || cone->ParentNode == null)
            return;

        // The arrow's rotation pivot is the player's spot, and rotating the arrow does not move it.
        var parent = cone->ParentNode;
        var playerScreen = origin + new Vector2(
            parent->ScreenX + (parent->Transform.M11 * (cone->X + cone->OriginX)),
            parent->ScreenY + (parent->Transform.M22 * (cone->Y + cone->OriginY)));
        var pixelsPerUnit = component->MapScale * parent->Transform.M11 * scale;
        var playerWorld = player.Position;

        Vector2 ToScreen(Vector3 world) =>
            playerScreen + (new Vector2(world.X - playerWorld.X, world.Z - playerWorld.Z) * pixelsPerUnit);

        var viewMin = origin + new Vector2(view->ScreenX, view->ScreenY);
        var viewMax = viewMin + new Vector2(view->Width * view->Transform.M11, view->Height * view->Transform.M22);

        LogLayout(component, image, view, ToScreen);

        var drawList = ImGui.GetBackgroundDrawList();
        var radius = 5f * ImGuiHelpers.GlobalScale;
        drawList.PushClipRect(viewMin, viewMax, true);
        // The route, from you through each point ahead, under the marks.
        var last = ToScreen(playerWorld);
        foreach (var next in route.Select(ToScreen))
        {
            drawList.AddLine(last, next, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.7f)), 4f * ImGuiHelpers.GlobalScale);
            drawList.AddLine(last, next, ImGui.GetColorU32(Theme.BrandPink), 2f * ImGuiHelpers.GlobalScale);
            last = next;
        }

        if (route.Count > 0)
            drawList.AddCircleFilled(last, 4f * ImGuiHelpers.GlobalScale, ImGui.GetColorU32(Theme.BrandPink));
        // Each name is written once; its other spots are known by their colour.
        var written = new HashSet<string>();
        // One group per entry: its points are split into areas, each shaded and named once.
        // Gathering nodes come with their own area size: shade a circle that big.
        foreach (var node in points.Where(p => p.Radius > 0))
        {
            var at = ToScreen(node.World);
            var tint = ImGui.GetColorU32(node.Color);
            var dot = radius * node.Size.X;
            var edge = ImGui.GetColorU32(node.Border);
            if (showZones)
            {
                drawList.AddCircleFilled(at, node.Radius * pixelsPerUnit, ImGui.GetColorU32(node.Color with { W = 0.22f }), 48);
                drawList.AddCircle(at, node.Radius * pixelsPerUnit, tint, 48, 1.5f);
            }

            if (!Icons.Draw(drawList, at, dot * 2.2f, node.Icon, tint, edge, node.BorderWidth))
            {
                drawList.AddCircleFilled(at, dot, tint);
                if (node.BorderWidth > 0f)
                    drawList.AddCircle(at, dot, edge, 0, node.BorderWidth);
            }

            if (written.Add(node.Name))
                Label(drawList, at, Icons.IsPicture(node.Icon) ? dot * 2.2f : dot, node.Size.Y, ImGui.GetColorU32(node.Text.Color), node.Name, ImGui.GetColorU32(node.Text.Border), node.Text.Width);
        }

        foreach (var entry in points.Where(p => p.Radius <= 0).GroupBy(p => (p.Name, p.Color, p.Size, p.Border, p.BorderWidth, p.Icon, p.Text)))
        {
            var dot = radius * entry.Key.Size.X;
            var edge = ImGui.GetColorU32(entry.Key.Border);
            var line = entry.Key.BorderWidth;
            var tint = ImGui.GetColorU32(entry.Key.Color);
            // The biggest area first, so that is the one that gets the name.
            var areas = Zones.Cluster(entry.Select(p => new Vector2(p.World.X, p.World.Z))).OrderByDescending(a => a.Count);
            var total = entry.Count();
            var up = entry.Count(p => !dead.ContainsKey(p.World));
            foreach (var area in areas)
            {
                var spots = area.Select(p => ToScreen(new Vector3(p.X, 0, p.Y))).ToList();
                // A dead monster's dot goes, but the area it belongs to is still drawn.
                var gone = dead.Keys.Select(d => ToScreen(new Vector3(d.X, 0, d.Z))).ToHashSet();
                var living = spots.Where(at => !gone.Contains(at)).ToList();
                var grouped = showZones && area.Count > 1;
                if (grouped)
                {
                    var outline = Zones.Outline(area).Select(p => ToScreen(new Vector3(p.X, 0, p.Y))).ToArray();
                    var fill = ImGui.GetColorU32(entry.Key.Color with { W = 0.22f });
                    for (var i = 1; i < outline.Length - 1; i++)
                        drawList.AddTriangleFilled(outline[0], outline[i], outline[i + 1], fill);
                    for (var i = 0; i < outline.Length; i++)
                        drawList.AddLine(outline[i], outline[(i + 1) % outline.Length], tint, 1.5f);
                }

                foreach (var at in living)
                {
                    Stroked(drawList, at, dot, dot * 2.2f, entry.Key.Icon, tint, line);
                    if (Icons.Draw(drawList, at, dot * 2.2f, entry.Key.Icon, tint, edge, line))
                        continue;

                    drawList.AddCircleFilled(at, dot, tint);
                    if (line > 0f)
                        drawList.AddCircle(at, dot, edge, 0, line);
                }

                // Where one of this area's monsters died: a small ring that fills until it is due back.
                foreach (var (world, wait) in dead)
                {
                    if (!rings || wait.Total <= TimeSpan.Zero || !area.Contains(new Vector2(world.X, world.Z)))
                        continue;

                    var at = ToScreen(world);
                    var small = radius * 0.8f;
                    small *= (Looks?.RingSize ?? 100) / 100f;
                    if (Looks?.RingShow != false)
                    {
                        if (Looks?.Look("ring") is { StrokeWidth: > 0f } framed)
                            drawList.AddCircle(at, small, ImGui.GetColorU32(framed.Stroke ?? new Vector4(0f, 0f, 0f, 1f)), 0,
                                ((Looks?.RingThickness ?? 2) + (framed.StrokeWidth.Value * 2f)) * ImGuiHelpers.GlobalScale);
                        Ring(drawList, at, small, wait, Looks?.RingColor is { } own ? ImGui.GetColorU32(own) : tint,
                        (Looks?.RingThickness ?? 2) * ImGuiHelpers.GlobalScale);
                    }

                    var counting = Looks?.Look("countdown");
                    using var countFont = Fonts.Push(counting?.Font ?? 0);
                    if (Looks?.RingCountdown != false)
                        Label(drawList, at, small, 0.9f * (Looks?.RingText ?? 100) / 100f, ImGui.GetColorU32(Looks?.RingTextColor ?? Vector4.One), $"{wait.Left:m\\:ss}", ImGui.GetColorU32(Looks?.RingTextBorderColor ?? new Vector4(0f, 0f, 0f, 1f)), Looks?.RingTextBorder ?? 2, counting?.Weight ?? 0f);
                }

                // With shading, one name in the middle of the area; without, one beside every dot.
                foreach (var at in grouped ? new List<Vector2> { spots.Aggregate(Vector2.Zero, (sum, p) => sum + p) / spots.Count } : living)
                {
                    if (!written.Add(entry.Key.Name))
                        break;

                    var label = total > 1 ? $"{entry.Key.Name} x{total}" : entry.Key.Name;
                    if (total > 1 && up < total)
                        label += $" ({up} up)";
                    var named = Looks?.Look("mapname");
                    if (named?.Off == true)
                        break;

                    using var nameFont = Fonts.Push(named?.Font ?? 0);
                    Label(drawList, at, !grouped && Icons.IsPicture(entry.Key.Icon) ? dot * 2.2f : dot, entry.Key.Size.Y * (named?.Size ?? 100) / 100f,
                        ImGui.GetColorU32(entry.Key.Text.Color), label, ImGui.GetColorU32(entry.Key.Text.Border),
                        entry.Key.Text.Width, named?.Weight ?? 0f);
                }
            }
        }

        if (Highlight is { } spotlight)
        {
            Highlight = null;
            var at = ToScreen(spotlight);
            var pulse = 0.5f + (0.5f * MathF.Sin((float)ImGui.GetTime() * 4f));
            var reach = (20f + (4f * pulse)) * ImGuiHelpers.GlobalScale;
            drawList.AddCircleFilled(at, reach, ImGui.GetColorU32(new Vector4(0.35f, 0.86f, 1f, 0.25f)), 48);
            drawList.AddCircle(at, reach, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.8f)), 48, 4f * ImGuiHelpers.GlobalScale);
            drawList.AddCircle(at, reach, ImGui.GetColorU32(new Vector4(0.35f, 0.86f, 1f, 1f)), 48, 2f * ImGuiHelpers.GlobalScale);
            Icons.Draw(drawList, at, 11f * ImGuiHelpers.GlobalScale, Icons.Aetheryte,
                ImGui.GetColorU32(new Vector4(0.35f, 0.86f, 1f, 1f)), 0, 0f);
        }

        if (Pointed.Count > 0)
        {
            var reach = (13f + (3f * (0.5f + (0.5f * MathF.Sin((float)ImGui.GetTime() * 4f))))) * ImGuiHelpers.GlobalScale;
            foreach (var spot in Pointed)
            {
                var at = ToScreen(spot);
                drawList.AddCircleFilled(at, reach, ImGui.GetColorU32(new Vector4(1f, 0.45f, 0.72f, 0.3f)), 32);
                drawList.AddCircle(at, reach, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.8f)), 32, 4f * ImGuiHelpers.GlobalScale);
                drawList.AddCircle(at, reach, ImGui.GetColorU32(new Vector4(1f, 0.45f, 0.72f, 1f)), 32, 2f * ImGuiHelpers.GlobalScale);
                drawList.AddCircleFilled(at, 3f * ImGuiHelpers.GlobalScale, ImGui.GetColorU32(Vector4.One), 12);
            }

            Pointed.Clear();
        }

        drawList.PopClipRect();
    }

    private static void Ring(ImDrawListPtr drawList, Vector2 at, float radius, (TimeSpan Left, TimeSpan Total) wait, uint tint, float thickness)
    {
        var done = (float)Math.Clamp(1.0 - (wait.Left / wait.Total), 0.0, 1.0);
        drawList.AddCircle(at, radius, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.65f)), 32, thickness + 2f);
        if (done <= 0f)
            return;

        var top = -MathF.PI / 2f;
        drawList.PathArcTo(at, radius, top, top + (MathF.PI * 2f * done), 32);
        drawList.PathStroke(tint, ImDrawFlags.None, thickness);
    }

    /// <summary>The respawn rings again on the minimap, small and without the time.</summary>
    public void DrawMinimapRings(IReadOnlyDictionary<Vector3, (TimeSpan Left, TimeSpan Total)> dead) =>
        DrawMinimap(Array.Empty<(Vector3, Vector4, string, float, Vector2, Vector4, float, string, NameStyle)>(), dead);

    /// <summary>
    /// Dots on the minimap for the points within its circle. Like the world map marks, this only reads the game's
    /// window. The positions and sizes follow the open-source MiniMappingway plugin.
    /// </summary>
    public unsafe void DrawMinimap(IReadOnlyList<(Vector3 World, Vector4 Color, string Name, float Radius, Vector2 Size, Vector4 Border, float BorderWidth, string Icon, MapOverlay.NameStyle Text)> points,
        IReadOnlyDictionary<Vector3, (TimeSpan Left, TimeSpan Total)>? dead = null)
    {
        var navi = (AtkUnitBase*)gameGui.GetAddonByName<AtkUnitBase>("_NaviMap");
        var player = objectTable.LocalPlayer;
        if ((points.Count == 0 && (dead == null || dead.Count == 0)) || player == null || navi == null || !navi->IsVisible)
            return;

        var lockNode = navi->GetNodeById(4);
        var rotationNode = navi->GetNodeById(8);
        var mapNode = navi->GetNodeById(18);
        if (lockNode == null || rotationNode == null || mapNode == null)
            return;

        var lockBox = (AtkComponentCheckBox*)lockNode->GetComponent();
        var mapComponent = mapNode->GetComponent();
        if (lockBox == null || mapComponent == null)
            return;

        var image = mapComponent->UldManager.SearchNodeById(6);
        var territory = dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(clientState.TerritoryType);
        if (image == null || territory?.Map.ValueNullable is not { } map)
            return;

        // Pixels per yalm: the map's own scale, the minimap zoom and the size of the minimap on screen.
        var perYalm = map.SizeFactor / 100f * image->ScaleX * navi->Scale;
        var size = 218f * navi->Scale;
        var centre = ImGui.GetMainViewport().Pos + new Vector2(navi->X + (size / 2f), navi->Y + (size / 2f) - 5f);
        var reach = size * 0.315f;
        // With north unlocked the minimap turns with the camera, so the dots turn too.
        var turn = lockBox->IsChecked ? 0f : rotationNode->Rotation;
        var (sin, cos) = MathF.SinCos(turn);

        var drawList = ImGui.GetBackgroundDrawList();
        foreach (var point in points)
        {
            var offset = new Vector2(point.World.X - player.Position.X, point.World.Z - player.Position.Z) * perYalm;
            offset = new Vector2((cos * offset.X) - (sin * offset.Y), (sin * offset.X) + (cos * offset.Y));
            if (offset.Length() > reach)
                continue;

            // Smaller than on the world map, and never so big that it covers the minimap.
            var dot = Math.Clamp(3.5f * point.Size.X, 2f, 8f) * ImGuiHelpers.GlobalScale;
            Stroked(drawList, centre + offset, dot, dot * 1.8f, point.Icon, ImGui.GetColorU32(point.Color), Math.Min(point.BorderWidth, 2f));
            if (Icons.Draw(drawList, centre + offset, dot * 1.8f, point.Icon, ImGui.GetColorU32(point.Color),
                    ImGui.GetColorU32(point.Border), Math.Min(point.BorderWidth, 2f)))
                continue;

            drawList.AddCircleFilled(centre + offset, dot, ImGui.GetColorU32(point.Color));
            if (point.BorderWidth > 0f)
                drawList.AddCircle(centre + offset, dot, ImGui.GetColorU32(point.Border), 0, Math.Min(point.BorderWidth, 2f));
        }

        foreach (var (world, wait) in dead ?? new Dictionary<Vector3, (TimeSpan Left, TimeSpan Total)>())
        {
            var offset = new Vector2(world.X - player.Position.X, world.Z - player.Position.Z) * perYalm;
            offset = new Vector2((cos * offset.X) - (sin * offset.Y), (sin * offset.X) + (cos * offset.Y));
            if (offset.Length() <= reach && wait.Total > TimeSpan.Zero)
                if (Looks?.RingShow != false)
                    Ring(drawList, centre + offset, 4f * ImGuiHelpers.GlobalScale * (Looks?.RingSize ?? 100) / 100f, wait,
                    ImGui.GetColorU32(Looks?.RingColor ?? Theme.BrandPink), Looks?.RingThickness ?? 2);
        }
    }

    // The stroke outside a mark's outline, drawn first so the outline and mark sit on it.
    private void Stroked(ImDrawListPtr drawList, Vector2 at, float dot, float half, string icon, uint tint, float line)
    {
        if (line <= 0f || Looks?.Look("iconoutline") is not { Off: false, StrokeWidth: > 0f } all)
            return;

        var colour = ImGui.GetColorU32(all.Stroke ?? new Vector4(1f, 1f, 1f, 1f));
        var wide = line + (all.StrokeWidth.Value * 2f);
        if (!Icons.Draw(drawList, at, half, icon, tint, colour, wide))
            drawList.AddCircle(at, dot, colour, 0, wide);
    }

    // A name beside a dot, outlined so it reads on any map, at the entry's text size.
    internal static void Label(ImDrawListPtr drawList, Vector2 at, float dot, float textScale, uint tint, string label, uint edge, float border, float weight = 0f)
    {
        if (label.Length == 0 || label.StartsWith(NoName, StringComparison.Ordinal))
            return;

        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * textScale;
        var text = at + new Vector2(dot + 3f, -size / 2f);
        // The text drawn a little off in eight directions makes its border.
        if (border > 0f)
        {
            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    if (x != 0 || y != 0)
                        drawList.AddText(font, size, text + (new Vector2(x, y) * border), edge, label);
                }
            }
        }

        drawList.AddText(font, size, text, tint, label);
        for (var extra = 0.5f; extra <= weight + 0.01f; extra += 0.5f)
            drawList.AddText(font, size, text + new Vector2(extra, 0f), tint, label);
    }

    // Records the map node values when they change, with where the player lands, to check the maths against.
    private unsafe void LogLayout(AtkComponentMap* component, AtkResNode* image, AtkResNode* view, Func<Vector3, Vector2> toScreen)
    {
        if (!debugLogger.Enabled)
            return;

        var cone = (AtkResNode*)component->PlayerCone;
        var player = objectTable.LocalPlayer;
        var layout =
            $"overlay: image screen=({image->ScreenX:F0},{image->ScreenY:F0}) size=({image->Width},{image->Height}) " +
            $"transform=({image->Transform.M11:F3},{image->Transform.M22:F3}) pos=({image->X:F0},{image->Y:F0}) " +
            $"view=({view->ScreenX:F0},{view->ScreenY:F0} {view->Width}x{view->Height}) " +
            $"mapScale={component->MapScale:F3} mapOffset=({component->MapOffsetX:F1},{component->MapOffsetY:F1})";
        if (cone != null)
            layout += $" cone=({cone->ScreenX:F0},{cone->ScreenY:F0} origin {cone->OriginX:F0},{cone->OriginY:F0})";

        if (layout == lastLayout)
            return;

        lastLayout = layout;
        if (player != null)
            layout += $" playerDrawnAt={toScreen(player.Position)} playerWorld={player.Position}";
        if (cone != null && cone->ParentNode != null)
            layout += $" coneLocal=({cone->X:F0},{cone->Y:F0}) coneParent=({cone->ParentNode->ScreenX:F0},{cone->ParentNode->ScreenY:F0}) rotation={cone->Rotation:F2}";
        debugLogger.WriteFile($"{DateTime.Now:HH:mm:ss.fff} {layout}");
    }
}
