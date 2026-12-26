using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>Tells you when an A or S rank hunt mark is loaded near you, or a FATE appears in your zone.</summary>
public sealed class HuntAlert
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);

    private readonly IObjectTable objectTable;
    private readonly IDataManager data;
    private readonly IChatGui chat;
    private readonly IToastGui toasts;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private Dictionary<uint, byte>? ranks;
    private readonly IFateTable fateTable;
    private readonly IClientState clientState;
    private readonly HashSet<ushort> fatesSeen = new();
    private uint fateZone;
    private DateTime fatesSettled;

    public HuntAlert(IObjectTable objectTable, IDataManager data, IChatGui chat, IToastGui toasts, Configuration config, IPluginLog log,
        IFateTable fateTable, IClientState clientState)
    {
        this.objectTable = objectTable;
        this.data = data;
        this.chat = chat;
        this.toasts = toasts;
        this.config = config;
        this.log = log;
        this.fateTable = fateTable;
        this.clientState = clientState;
    }

    public void Tick()
    {
        if (timer.ElapsedMilliseconds < 1000)
            return;

        timer.Restart();
        WatchFates();
        var sText = config.HuntSText ?? config.HuntAlertText;
        var sSound = config.HuntSSound ?? config.HuntAlertSound;
        if (!config.HuntAlertText && !config.HuntAlertSound && !sText && !sSound)
            return;

        // Rank 2 is A, 3 is S.
        ranks ??= data.GetExcelSheet<NotoriousMonster>().Where(n => n.BNpcName.RowId != 0 && n.Rank is 2 or 3)
            .GroupBy(n => n.BNpcName.RowId).ToDictionary(g => g.Key, g => g.First().Rank);

        var now = DateTime.UtcNow;
        foreach (var obj in objectTable)
        {
            if (obj is not IBattleNpc { IsDead: false, IsTargetable: true } npc || !ranks.TryGetValue(npc.NameId, out var rank))
                continue;

            var text = rank == 3 ? sText : config.HuntAlertText;
            var sound = rank == 3 ? sSound : config.HuntAlertSound;
            if (!text && !sound)
                continue;

            if (config.HuntTold.TryGetValue(npc.GameObjectId, out var at) && now - at < Quiet)
                continue;

            // Kept in the config, so it outlasts a reload; old ones are dropped.
            foreach (var old in config.HuntTold.Where(t => now - t.Value >= Quiet).Select(t => t.Key).ToList())
                config.HuntTold.Remove(old);
            config.HuntTold[npc.GameObjectId] = now;
            Plugin.PluginInterface.SavePluginConfig(config);
            var message = $"{(rank == 3 ? "S" : "A")} rank hunt mark nearby: {npc.Name.TextValue}";
            Tell(message, text, sound);
            log.Information("[Hunt] {0}.", message);
        }
    }

    private void Tell(string message, bool text, bool sound)
    {
        if (text)
        {
            chat.Say(message);
            toasts.ShowNormal(message);
        }

        if (sound)
            UIGlobals.PlayChatSoundEffect(6);
    }

    // What's already up when you arrive isn't news, so a zone gets a few seconds to fill in first.
    private void WatchFates()
    {
        if (!config.FateAlertText && !config.FateAlertSound)
        {
            fateZone = 0;
            return;
        }

        var now = DateTime.UtcNow;
        if (clientState.TerritoryType != fateZone)
        {
            fateZone = clientState.TerritoryType;
            fatesSeen.Clear();
            fatesSettled = now.AddSeconds(10);
        }

        foreach (var fate in fateTable)
        {
            var name = fate.Name.TextValue;
            if (name.Length == 0 || !fatesSeen.Add(fate.FateId) || now < fatesSettled)
                continue;

            var message = $"FATE up: {name}";
            Tell(message, config.FateAlertText, config.FateAlertSound);
            log.Information("[Fate] {0}.", message);
        }
    }
}
