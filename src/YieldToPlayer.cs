using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace MapSidebar;

// When you move or press something yourself, whatever Lantern is doing steps aside, and carries on once you've
// been still for a moment.
public sealed partial class MapSidebarWindow
{
    private long lastInput;
    private bool yielding, heldFarm, heldFates, heldGather, heldFish, heldAttune;

    public IGamepadState? Gamepad { get; set; }

    /// <summary>True while Lantern is waiting for you; nothing automatic is ticked then.</summary>
    public bool Yielding => yielding;

    // Keys as the game binds them, so it follows yours. The game leaves these up while you type.
    private static readonly InputId[] TakeOver = BuildTakeOver();

    private static InputId[] BuildTakeOver()
    {
        var keys = new System.Collections.Generic.List<InputId>
        {
            InputId.MOVE_FORE, InputId.MOVE_BACK, InputId.MOVE_LEFT, InputId.MOVE_RIGHT, InputId.MOVE_STRIFE_L,
            InputId.MOVE_STRIFE_R, InputId.MOVE_AND_STEER, InputId.JUMP, InputId.AUTORUN_KEY,
        };
        // Hotbar buttons: you're using a skill or an item.
        foreach (var name in Enum.GetNames<InputId>())
            if (name.StartsWith("HOTBAR_", StringComparison.Ordinal) && name.Length > 7 && char.IsDigit(name[7]))
                keys.Add(Enum.Parse<InputId>(name));
        return keys.ToArray();
    }

    private unsafe bool Pressing()
    {
        var input = UIInputData.Instance();
        if (input != null)
            foreach (var key in TakeOver)
                if (input->IsInputIdDown(key))
                    return true;

        return Gamepad != null && Gamepad.LeftStick.LengthSquared() > 0.15f * 0.15f;
    }

    /// <summary>Call every frame, before anything that moves or acts.</summary>
    public void YieldTick()
    {
        var pressing = config.YieldToPlayer && Pressing();
        var now = Environment.TickCount64;
        if (pressing)
            lastInput = now;

        if (!yielding)
        {
            if (!pressing || !(farm.Name != null && !farm.Paused || Fates.Active && !Fates.Paused
                    || gather.Active && !gather.Paused || fish.Active && !fish.Paused || attune.Active && !attune.Paused
                    || navigation.Travelling
                    || Patrol.Active || repairing.Active || purchase != null || boards != null))
                return;

            yielding = true;
            if (heldFarm = farm.Name != null && !farm.Paused)
                farm.Pause();
            if (heldFates = Fates.Active && !Fates.Paused)
                Fates.Pause();
            if (heldGather = gather.Active && !gather.Paused)
                gather.Pause();
            if (heldFish = fish.Active && !fish.Paused)
                fish.Pause();
            if (heldAttune = attune.Active && !attune.Paused)
                attune.Pause();
            // A plain trip keeps its destination; the paused runs have dropped theirs.
            navigation.Hold();
            log.Information("[Move] You took over; waiting.");
            return;
        }

        // Still busy with what you started: casting, talking, crafting or between areas.
        if (!config.YieldToPlayer
            || (!condition[ConditionFlag.Casting] && !condition[ConditionFlag.Occupied] && !condition[ConditionFlag.OccupiedInEvent]
                && !condition[ConditionFlag.OccupiedInQuestEvent] && !condition[ConditionFlag.Crafting]
                && !condition[ConditionFlag.BetweenAreas] && now - lastInput >= config.YieldSeconds * 1000L))
        {
            yielding = false;
            navigation.Release();
            if (heldFarm && farm.Paused)
                farm.Resume();
            if (heldFates && Fates.Paused)
                Fates.Resume();
            if (heldGather && gather.Paused)
                gather.Resume();
            if (heldFish && fish.Paused)
                fish.Resume();
            if (heldAttune && attune.Paused)
                attune.Resume();
            heldFarm = heldFates = heldGather = heldFish = heldAttune = false;
            log.Information("[Move] Carrying on.");
        }
    }

    // Your own Pause, Resume or Stop decides from here; nothing held for a moment is resumed over it.
    private void ForgetHeld() => heldFarm = heldFates = heldGather = heldFish = heldAttune = false;
}
