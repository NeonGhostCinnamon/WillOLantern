using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace MapSidebar;

// Crafting at a little anvil, the burst for a new level, and the pile of boxes while your bags are full.
public sealed partial class MapSidebarWindow
{
    private const double LevelTime = 4.5;

    private double selfMadeAt = -10, selfLevelAt = -10, selfFullAt = -10;
    private bool selfSynthesis, selfBagsFull;
    private uint selfLevelJob;
    private int selfLevel;
    private long selfBagsAsked;

    private bool SelfMade => ImGui.GetTime() - selfMadeAt < WinTime;

    private bool SelfLevelled => ImGui.GetTime() - selfLevelAt < LevelTime;

    private bool SelfCrafting => selfSynthesis || condition[ConditionFlag.Crafting] || condition[ConditionFlag.PreparingToCraft];

    private unsafe void WatchMore(IPlayerCharacter player)
    {
        var time = ImGui.GetTime();
        var window = gameGui.GetAddonByName("Synthesis");
        var synthesis = !window.IsNull && window.IsVisible;
        if (selfSynthesis && !synthesis)
            selfMadeAt = time;
        selfSynthesis = synthesis;

        // Only a level gained on the class you're on; changing class is not one. It's your own level that is watched,
        // not the one you're synced to, or leaving a FATE would look like gaining levels.
        var job = player.ClassJob.RowId;
        var state = PlayerState.Instance();
        var index = player.ClassJob.ValueNullable?.ExpArrayIndex ?? -1;
        var level = state != null && index >= 0 && index < state->ClassJobLevels.Length ? state->ClassJobLevels[index] : 0;
        if (config.PixelLevelUp && job == selfLevelJob && level > selfLevel && selfLevel > 0)
        {
            selfLevelAt = time;
            log.Information("[Sky] Your pixel self reaches level {0}.", level);
        }

        (selfLevelJob, selfLevel) = (job, level);

        if (Environment.TickCount64 - selfBagsAsked < 1000)
            return;

        selfBagsAsked = Environment.TickCount64;
        var bags = InventoryManager.Instance();
        var full = config.PixelBags && bags != null && !condition[ConditionFlag.BetweenAreas] && bags->GetEmptySlotsInBag() == 0;
        if (full && !selfBagsFull)
            selfFullAt = time;
        selfBagsFull = full;
    }

    // What you've just made, held up over your head.
    private void DrawMade(ImDrawListPtr draw, Vector2 body, float pixel, float alpha)
    {
        if (!SelfMade)
            return;

        var up = (float)Math.Clamp((ImGui.GetTime() - selfMadeAt) / 0.5, 0, 1);
        var at = body + new Vector2((SelfWide / 2f) - 3f, 13f - (8f * up)) * pixel;
        at = new(MathF.Floor(at.X), MathF.Floor(at.Y));
        void Block(float x, float y, float wide, float high, Vector3 colour) =>
            draw.AddRectFilled(at + new Vector2(x, y) * pixel, at + new Vector2(x + wide, y + high) * pixel,
                ImGui.GetColorU32(new Vector4(colour, alpha)));
        Block(-1, -1, 8, 8, new(0.1f, 0.07f, 0.12f));
        Block(0, 0, 6, 6, new(0.62f, 0.82f, 0.93f));
        Block(1, 1, 2, 1, Vector3.One);
    }

    private void DrawBoxes(ImDrawListPtr draw, Vector2 body, float pixel, float alpha)
    {
        if (!selfBagsFull)
            return;

        var sway = MathF.Sin((float)ImGui.GetTime() * 3.5f);
        for (var i = 0; i < 3; i++)
        {
            var at = body + new Vector2((SelfWide / 2f) - 4f + (sway * i), 2f - (i * 6f)) * pixel;
            at = new(MathF.Round(at.X), MathF.Round(at.Y));
            void Block(float x, float y, float wide, float high, Vector3 colour) =>
                draw.AddRectFilled(at + new Vector2(x, y) * pixel, at + new Vector2(x + wide, y + high) * pixel,
                    ImGui.GetColorU32(new Vector4(colour, alpha)));
            Block(-1, -1, 10, 8, new(0.1f, 0.07f, 0.12f));
            Block(0, 0, 8, 6, new(0.79f, 0.6f, 0.38f));
            Block(3, 0, 2, 6, new(0.91f, 0.78f, 0.55f));
        }
    }

    // Fireworks, a ring of light at your feet, and the new level.
    private void DrawLevelUp(ImDrawListPtr draw, Vector2 body, float pixel, float alpha)
    {
        if (!SelfLevelled)
            return;

        var time = ImGui.GetTime() - selfLevelAt;
        draw.PushClipRectFullScreen();
        var spots = new[] { (-4f, 2f, new Vector3(1f, 0.37f, 0.69f)), (SelfWide + 4f, 4f, new Vector3(0.36f, 0.75f, 0.92f)), (SelfWide - 2f, -8f, new Vector3(1f, 0.69f, 0.13f)) };
        for (var j = 0; j < spots.Length; j++)
        {
            var (x, y, colour) = spots[j];
            var out_ = (float)((time + (j * 0.4)) % 1.4);
            for (var i = 0; i < 8; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.PI / 4f);
                var at = body + new Vector2(x + (cos * out_ * 8f), y + (sin * out_ * 8f)) * pixel;
                draw.AddRectFilled(at, at + new Vector2(pixel), ImGui.GetColorU32(new Vector4(colour, alpha * (1f - (out_ / 1.4f)))));
            }
        }

        var ring = (float)(time % 1.0);
        var middle = body + new Vector2(SelfWide / 2f, SelfHigh - 1f) * pixel;
        var half = new Vector2((2f + (ring * 12f)) * pixel, pixel);
        draw.AddRectFilled(middle - half, middle + half, ImGui.GetColorU32(new Vector4(1f, 0.86f, 0.36f, alpha * (1f - ring))));
        draw.PopClipRect();
    }
}
