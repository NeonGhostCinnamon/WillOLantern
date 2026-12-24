using System;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>
/// Turns the chosen combat plugin on and off through its plugin interface (IPC), like WahTools does,
/// instead of typing chat commands. Custom still uses chat commands.
/// </summary>
public sealed class CombatBridge : IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;

    // ---- Rotation Solver Reborn
    private readonly ICallGateSubscriber<RsrState, object> rsrMode;
    private readonly ICallGateSubscriber<uint, object> rsrAddPriority;
    private readonly ICallGateSubscriber<uint, object> rsrRemovePriority;
    private readonly ICallGateSubscriber<bool> rsrActive;

    // ---- BossMod / BossMod Reborn (same "BossMod." interface)
    private const string BossModPreset = "VBM Default";
    private readonly ICallGateSubscriber<string, string?> bmGetPreset;
    private readonly ICallGateSubscriber<string?> bmGetActive;
    private readonly ICallGateSubscriber<string, bool> bmSetActive;
    private readonly ICallGateSubscriber<bool> bmClearActive;

    // ---- Wrath Combo (borrows control with a "lease" until we give it back)
    private const string WrathCallback = "WillOLantern$Wrath";
    private readonly ICallGateSubscriber<string, string, string?, Guid?> wrathRegister;
    private readonly ICallGateSubscriber<Guid, object> wrathRelease;
    private readonly ICallGateSubscriber<Guid, bool, WrathResult> wrathSetAuto;
    private readonly ICallGateSubscriber<Guid, WrathResult> wrathJobReady;
    private readonly ICallGateSubscriber<Guid, WrathOption, object, WrathResult> wrathSetConfig;
    private readonly ICallGateProvider<int, string, object> wrathCancelled;
    private Guid? wrathLease;

    private CombatPlugin? running;
    private uint prioritized;

    /// <summary>
    /// The combat plugin was already fighting before we started (Rotation Solver on, or a BossMod
    /// preset active). Then we leave its mode/preset alone and don't turn it off afterwards.
    /// </summary>
    private bool wasAlreadyOn;

    public CombatBridge(IDalamudPluginInterface pi, ICommandManager commands, IPluginLog log)
    {
        this.pi = pi;
        this.commands = commands;
        this.log = log;
        rsrMode = pi.GetIpcSubscriber<RsrState, object>("RotationSolverReborn.ChangeOperatingMode");
        rsrAddPriority = pi.GetIpcSubscriber<uint, object>("RotationSolverReborn.AddPriorityNameID");
        rsrRemovePriority = pi.GetIpcSubscriber<uint, object>("RotationSolverReborn.RemovePriorityNameID");
        rsrActive = pi.GetIpcSubscriber<bool>("RotationSolverReborn.AutorotationActive");

        bmGetPreset = pi.GetIpcSubscriber<string, string?>("BossMod.Presets.Get");
        bmGetActive = pi.GetIpcSubscriber<string?>("BossMod.Presets.GetActive");
        bmSetActive = pi.GetIpcSubscriber<string, bool>("BossMod.Presets.SetActive");
        bmClearActive = pi.GetIpcSubscriber<bool>("BossMod.Presets.ClearActive");

        wrathRegister = pi.GetIpcSubscriber<string, string, string?, Guid?>("WrathCombo.RegisterForLeaseWithCallback");
        wrathRelease = pi.GetIpcSubscriber<Guid, object>("WrathCombo.ReleaseControl");
        wrathSetAuto = pi.GetIpcSubscriber<Guid, bool, WrathResult>("WrathCombo.SetAutoRotationState");
        wrathJobReady = pi.GetIpcSubscriber<Guid, WrathResult>("WrathCombo.SetCurrentJobAutoRotationReady");
        wrathSetConfig = pi.GetIpcSubscriber<Guid, WrathOption, object, WrathResult>("WrathCombo.SetAutoRotationConfigState");

        // Wrath calls this if it takes control back (for example the player turned it off).
        wrathCancelled = pi.GetIpcProvider<int, string, object>($"{WrathCallback}.WrathComboCallback");
        wrathCancelled.RegisterAction((reason, info) =>
        {
            log.Warning($"Wrath Combo took control back (reason {reason}: {info}).");
            wrathLease = null;
            if (running == CombatPlugin.WrathCombo)
                running = null;
        });
    }

    public bool Running => running != null;

    public static bool IsLoaded(IDalamudPluginInterface pi, CombatPlugin plugin) => plugin switch
    {
        CombatPlugin.RotationSolver => IpcUtil.IsLoaded(pi, "RotationSolver"),
        CombatPlugin.BossMod => IpcUtil.IsLoaded(pi, "BossMod") || IpcUtil.IsLoaded(pi, "BossModReborn"),
        CombatPlugin.WrathCombo => IpcUtil.IsLoaded(pi, "WrathCombo"),
        _ => true,
    };

    /// <summary>Starts fighting. Returns an error to show the player, or null when it worked.</summary>
    public string? Start(CombatPlugin plugin, uint mobNameId, string customOn)
    {
        if (running == plugin)
        {
            // Rotation Solver can switch itself off after each fight: switch it back on for the next one.
            // Rotation Solver can switch itself off after a fight: Manual again for the next one.
            if (plugin == CombatPlugin.RotationSolver && !IpcUtil.Try(() => rsrActive.InvokeFunc(), true))
                IpcUtil.Try(() => rsrMode.InvokeAction(RsrState.Manual));
            Prioritize(mobNameId);
            return null;
        }
        if (running != null)
            Stop(string.Empty);

        if (!IsLoaded(pi, plugin))
            return $"{Name(plugin)} isn't installed or is turned off.";

        try
        {
            switch (plugin)
            {
                case CombatPlugin.RotationSolver:
                    // Already on: keep the player's mode. Otherwise Manual: attack whatever we target
                    // straight away (we pick the monster ourselves).
                    // Manual attacks whatever we target straight away. Auto (for non-tanks) only fights
                    // monsters that are already in a fight, so an idle monster would just be stared at.
                    // If it was on before, it's switched back on (Auto) afterwards.
                    wasAlreadyOn = IpcUtil.Try(() => rsrActive.InvokeFunc(), false);
                    rsrMode.InvokeAction(RsrState.Manual);
                    break;

                case CombatPlugin.BossMod:
                    // A preset is already running: keep the player's own.
                    wasAlreadyOn = !string.IsNullOrEmpty(bmGetActive.InvokeFunc());
                    if (wasAlreadyOn)
                        break;
                    if (bmGetPreset.InvokeFunc(BossModPreset) == null)
                        return $"BossMod has no \"{BossModPreset}\" preset to fight with. BossMod Reborn doesn't come with one: "
                            + "make a preset with that name, or pick another combat plugin in Settings.";
                    if (!bmSetActive.InvokeFunc(BossModPreset))
                        return $"BossMod wouldn't turn on its \"{BossModPreset}\" preset.";
                    break;

                case CombatPlugin.WrathCombo:
                {
                    // Wrath puts back the player's own settings when we release control.
                    wasAlreadyOn = false;
                    var error = StartWrath();
                    if (error != null)
                        return error;
                    break;
                }

                default:
                    wasAlreadyOn = false;
                    if (string.IsNullOrWhiteSpace(customOn))
                        return "Set a \"turn on\" command for your combat plugin in Settings.";
                    commands.ProcessCommand(customOn);
                    break;
            }
        }
        catch (Exception e)
        {
            log.Warning(e, $"Could not start {Name(plugin)}.");
            return $"Couldn't talk to {Name(plugin)} ({e.Message}). It may need updating.";
        }

        running = plugin;
        Prioritize(mobNameId);
        return null;
    }

    /// <summary>Stops fighting and hands control back to the player.</summary>
    public void Stop(string customOff)
    {
        var was = running;
        var leaveOn = wasAlreadyOn;
        running = null;
        wasAlreadyOn = false;
        try
        {
            if (prioritized != 0)
            {
                IpcUtil.Try(() => rsrRemovePriority.InvokeAction(prioritized));
                prioritized = 0;
            }

            switch (was)
            {
                case CombatPlugin.RotationSolver:
                    rsrMode.InvokeAction(leaveOn ? RsrState.Auto : RsrState.Off);
                    break;
                case CombatPlugin.BossMod:
                    if (!leaveOn && bmGetActive.InvokeFunc() == BossModPreset)
                        bmClearActive.InvokeFunc();
                    break;
                case CombatPlugin.WrathCombo:
                    if (wrathLease is { } lease)
                        wrathRelease.InvokeAction(lease);
                    wrathLease = null;
                    break;
                case CombatPlugin.Custom:
                    commands.ProcessCommand(customOff);
                    break;
            }
        }
        catch (Exception e)
        {
            log.Warning(e, $"Could not stop {(was is { } p ? Name(p) : "the combat plugin")} cleanly.");
        }
    }

    /// <summary>Rotation Solver: go for this monster first.</summary>
    private void Prioritize(uint nameId)
    {
        if (running != CombatPlugin.RotationSolver || nameId == 0 || nameId == prioritized)
            return;
        if (prioritized != 0)
            IpcUtil.Try(() => rsrRemovePriority.InvokeAction(prioritized));
        if (IpcUtil.Try(() => rsrAddPriority.InvokeAction(nameId)))
            prioritized = nameId;
    }

    private string? StartWrath()
    {
        wrathLease = wrathRegister.InvokeFunc("WillOLantern", "Will-o-Lantern", WrathCallback);
        if (wrathLease is not { } lease)
            return "Wrath Combo refused control (see Wrath's log for why).";

        if (!Ok(wrathSetAuto.InvokeFunc(lease, true)))
        {
            Release();
            return "Wrath Combo wouldn't turn on auto-rotation.";
        }
        if (!Ok(wrathJobReady.InvokeFunc(lease)))
        {
            Release();
            return "Wrath Combo couldn't get your current job ready for auto-rotation.";
        }

        // Same settings WahTools uses for solo hunting: fight the target we pick, even outside combat.
        Set(lease, WrathOption.DPSRotationMode, 0);          // Manual: our target
        Set(lease, WrathOption.HealerRotationMode, 2);       // Lowest current HP
        Set(lease, WrathOption.InCombatOnly, false);
        Set(lease, WrathOption.OnlyAttackInCombat, false);
        Set(lease, WrathOption.IncludeNPCs, true);
        return null;

        void Release()
        {
            IpcUtil.Try(() => wrathRelease.InvokeAction(lease));
            wrathLease = null;
        }
    }

    private void Set(Guid lease, WrathOption option, object value)
    {
        var result = IpcUtil.Try(() => wrathSetConfig.InvokeFunc(lease, option, value), WrathResult.IPCDisabled);
        if (!Ok(result))
            log.Warning($"Wrath setting {option} didn't apply: {result}");
    }

    private static bool Ok(WrathResult r) => r is WrathResult.Okay or WrathResult.OkayWorking;

    public static string Name(CombatPlugin plugin) => plugin switch
    {
        CombatPlugin.RotationSolver => "Rotation Solver",
        CombatPlugin.BossMod => "BossMod",
        CombatPlugin.WrathCombo => "Wrath Combo",
        _ => "your combat plugin",
    };

    public void Dispose()
    {
        Stop(string.Empty);
        wrathCancelled.UnregisterAction();
    }

    // Copies of the other plugins' enums (sent across by value).

    private enum RsrState : byte
    {
        Off = 0,
        Auto = 1,
        TargetOnly = 2,
        Manual = 3,
    }

    private enum WrathResult
    {
        Okay = 0,
        OkayWorking = 1,
        IPCDisabled = 10,
        InvalidLease = 11,
        BlacklistedLease = 12,
        Duplicate = 13,
        PlayerNotAvailable = 14,
        InvalidConfiguration = 15,
        InvalidValue = 16,
    }

    private enum WrathOption
    {
        InCombatOnly = 0,
        DPSRotationMode = 1,
        HealerRotationMode = 2,
        IncludeNPCs = 12,
        OnlyAttackInCombat = 13,
    }
}

internal static class IpcUtil
{
    public static T Try<T>(Func<T> f, T fallback)
    {
        try { return f(); }
        catch { return fallback; }
    }

    public static bool Try(Action a)
    {
        try { a(); return true; }
        catch { return false; }
    }

    public static bool IsLoaded(IDalamudPluginInterface pi, string internalName)
        => pi.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
}