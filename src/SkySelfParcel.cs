using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;

namespace MapSidebar;

// While another plugin has a job from you, your pixel self carries a glass box on its back with that plugin's icon inside.
public sealed partial class MapSidebarWindow
{
    private static readonly HttpClient ParcelWeb = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Dictionary<string, Task<IDalamudTextureWrap?>> ParcelIcons = new();

    // Null when nothing is handed over; empty for a job with no plugin to name.
    private string? ParcelFor => !config.PixelParcel || !Handing ? null : loading is { } soon ? soon.Target.Plugin : handedPlugin;

    public static void DisposeParcelIcons()
    {
        foreach (var fetch in ParcelIcons.Values)
            fetch.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result?.Dispose(); });
        ParcelIcons.Clear();
    }

    // The plugin's own icon, from the address in its listing; fetched once, and null until it has come.
    private IDalamudTextureWrap? ParcelIcon(string plugin)
    {
        if (plugin.Length == 0)
            return null;

        if (!ParcelIcons.TryGetValue(plugin, out var fetch))
        {
            var url = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == plugin)?.Manifest.IconUrl;
            ParcelIcons[plugin] = fetch = FetchIcon(plugin, url);
        }

        return fetch.IsCompletedSuccessfully ? fetch.Result : null;
    }

    private async Task<IDalamudTextureWrap?> FetchIcon(string plugin, string? url)
    {
        if (string.IsNullOrEmpty(url))
            return null;

        try
        {
            var bytes = await ParcelWeb.GetByteArrayAsync(url);
            return await Plugin.Textures.CreateFromImageAsync(bytes);
        }
        catch (Exception ex)
        {
            log.Information("[Sky] No icon for {0}: {1}", plugin, ex.Message);
            return null;
        }
    }

    // Behind the character goes the parcel; the strap goes on afterwards, across its front.
    private void DrawParcel(ImDrawListPtr draw, Vector2 at, float pixel, SelfPose pose, float alpha, bool strap)
    {
        if (ParcelFor is not { } plugin || selfDead)
            return;

        var (from, cell) = SelfOrigin(at, pixel, pose);
        var back = pose.Walking && !pose.Left ? -1f : 1f;
        var feet = from + new Vector2(SelfSprite.Wide / 2f, SelfSprite.High - 3f) * cell;
        Vector2 At(float x, float y) => new(MathF.Round(feet.X + (x * back * cell)), MathF.Round(feet.Y + (y * cell)));
        uint Of(float r, float g, float b) => ImGui.GetColorU32(new Vector4(r, g, b, alpha));
        void Block(float x1, float y1, float x2, float y2, uint colour) =>
            draw.AddRectFilled(Vector2.Min(At(x1, y1), At(x2, y2)), Vector2.Max(At(x1, y1), At(x2, y2)), colour);

        var edge = Of(0.1f, 0.07f, 0.12f);
        if (strap)
        {
            // From under the chin to the hip: the head is everything above 14 cells up.
            var leather = Of(0.5f, 0.33f, 0.22f);
            // In whole cells like the rest, not a smooth line that shimmers as it moves.
            for (var i = 0; i <= 13; i++)
            {
                var y = -13 + (int)MathF.Round(i * 8 / 13f);
                Block(8 - i, y, 7 - i, y + 2, leather);
            }

            return;
        }

        // A glass box: the sky shows through it, and the plugin's icon sits inside.
        var frame = Of(0.81f, 0.94f, 1f);
        Block(7, -33, 28, -10, ImGui.GetColorU32(new Vector4(0.67f, 0.88f, 1f, alpha * 0.22f)));

        // To the side the head doesn't cover.
        if (ParcelIcon(plugin) is { } icon)
        {
            var low = Vector2.Min(At(12, -29), At(26, -15));
            var high = Vector2.Max(At(12, -29), At(26, -15));
            draw.AddImage(icon.Handle, low, high, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)));
        }

        Block(7, -33, 28, -32, frame);
        Block(7, -11, 28, -10, frame);
        Block(7, -33, 8, -10, frame);
        Block(27, -33, 28, -10, frame);
        var shine = Of(1f, 1f, 1f);
        foreach (var (x, y) in new[] { (7, -33), (26, -33), (7, -12), (26, -12) })
            Block(x, y, x + 2, y + 2, shine);
        for (var i = 0; i < 4; i++)
            Block(22 + i, -27 - i, 23 + i, -26 - i, shine);
    }
}
