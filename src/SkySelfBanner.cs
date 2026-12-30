using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;

namespace MapSidebar;

// In a FATE your pixel self plants a war banner, which fills with gold as the FATE does. Won, it cheers;
// lost, the banner falls.
public sealed partial class MapSidebarWindow
{
    private const double FateResultTime = 3.5;

    private ushort selfFate, selfFateDone;
    private double selfFateSeen = -100, selfFateOverAt = -100;
    private int selfFateProgress;
    private bool selfFateWon;

    private bool SelfFateOver => ImGui.GetTime() - selfFateOverAt < FateResultTime;

    // A few seconds over, so the banner isn't put away between one of its monsters and the next.
    private bool SelfInFate => selfFate != 0 && ImGui.GetTime() - selfFateSeen < 8;

    private unsafe void WatchFate()
    {
        var time = ImGui.GetTime();
        var manager = FateManager.Instance();
        var current = manager == null ? null : manager->CurrentFate;
        // Only while you're fighting one of its own: standing or hunting inside its circle isn't taking part.
        var target = objectTable.LocalPlayer?.TargetObject;
        var taking = current != null && condition[ConditionFlag.InCombat] && target != null
            && ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->FateId == current->FateId;
        if (taking && current->FateId != selfFateDone)
        {
            selfFate = current->FateId;
            selfFateSeen = time;
        }

        if (selfFate == 0)
            return;

        // Walked off and left it: how it ends is no longer yours.
        if (time - selfFateSeen > 30)
        {
            (selfFate, selfFateProgress) = (0, 0);
            return;
        }

        var fate = fateTable.FirstOrDefault(f => f.FateId == selfFate);
        if (fate != null)
            selfFateProgress = fate.Progress;
        var won = fate?.State == Dalamud.Game.ClientState.Fates.FateState.Ended || selfFateProgress >= 100;
        if (!won && fate?.State != Dalamud.Game.ClientState.Fates.FateState.Failed)
            return;

        (selfFateWon, selfFateOverAt, selfFateDone, selfFate) = (won, time, selfFate, 0);
        if (won)
            selfFateProgress = 100;
        log.Information("[Sky] Your pixel self's FATE is {0}.", won ? "won" : "lost");
    }

    private void DrawFateBanner(ImDrawListPtr draw, Vector2 body, float pixel, SelfPose pose, float alpha)
    {
        var time = ImGui.GetTime();
        var won = SelfFateOver && selfFateWon;
        var lost = SelfFateOver && !selfFateWon || selfDead;
        Vector2 At(float x, float y) => body + new Vector2(MathF.Floor(x * pixel), MathF.Floor(y * pixel));
        uint Of(float r, float g, float b) => ImGui.GetColorU32(new Vector4(r, g, b, alpha));

        // The creature, under the flag. It sinks away when the FATE is won.
        var (art, creature) = SelfFoes[selfFoe];
        var sunk = won ? (float)Math.Clamp((time - selfFateOverAt) / 1.2, 0, 1) : 0f;
        if (sunk < 1f)
        {
            var hop = lost ? MathF.Abs(MathF.Sin((float)time * 6f)) * 3f : pose.Into % 1.1 > 0.8 ? 1f : 0f;
            DrawSelfArt(draw, art, At(-17f, SelfHigh - art.Length - hop + MathF.Floor(sunk * 5f)), pixel, creature, alpha * (1f - sunk));
        }

        // Planted beside you; lost, it goes over away from you about its foot.
        var fall = SelfFateOver && !selfFateWon ? (float)Math.Clamp((time - selfFateOverAt) / 0.6, 0, 1) : 0f;
        var pivot = At(-2, SelfHigh);
        var (sin, cos) = MathF.SinCos(-fall * MathF.PI * 0.47f);
        Vector2 Turn(float x, float y)
        {
            var from = At(x, y) - pivot;
            return pivot + new Vector2((from.X * cos) - (from.Y * sin), (from.X * sin) + (from.Y * cos));
        }

        void Block(float x1, float y1, float x2, float y2, uint colour) =>
            draw.AddQuadFilled(Turn(x1, y1), Turn(x2, y1), Turn(x2, y2), Turn(x1, y2), colour);
        var edge = Of(0.1f, 0.07f, 0.12f);
        var wave = fall > 0f ? 0f : MathF.Round(MathF.Sin((float)time * 4f));
        Block(-4, -5, -1, SelfHigh, edge);
        Block(-3, -4, -2, SelfHigh, Of(0.54f, 0.42f, 0.28f));
        Block(-16, -5 + wave, -3, 5 + wave, edge);
        Block(-15, -4 + wave, -3, 4 + wave, Of(0.27f, 0.25f, 0.31f));
        var filled = 12f * Math.Clamp(selfFateProgress, 0, 100) / 100f;
        Block(-3 - filled, -4 + wave, -3, 4 + wave, Of(1f, 0.69f, 0.13f));
        // A diamond on the cloth.
        Block(-10, -2 + wave, -8, 2 + wave, Of(1f, 1f, 1f));
        Block(-11, -1 + wave, -7, 1 + wave, Of(1f, 1f, 1f));
    }
}
