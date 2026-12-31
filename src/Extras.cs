using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Action = System.Action;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MapSidebar;

/// <summary>One finished run, for the history.</summary>
public sealed class RunRecord
{
    public DateTime At { get; set; }
    public string Summary { get; set; } = string.Empty;

    /// <summary>Hunting, Gathering, Fishing or FATEs; empty on runs kept before this was.</summary>
    public string Kind { get; set; } = string.Empty;
}

/// <summary>Things around a run: warnings before it, gear and food during it, sounds and history after it.</summary>
public sealed class Extras : IDisposable
{
    private const string Prefix = "WOL1:";
    // Settings that hold chat commands or private addresses never travel in a shared code.
    private static readonly string[] Private =
    {
        nameof(Configuration.AutomationOn),
        "DiscordWebhook", "HandedPlugin", "HandedStop", "HandedJob", "HandedGame", "CombatStartCommand", "CombatStopCommand", "GatherCommand", "HuntCommand", "FishCommand",
        "TurnedOn", "TurnedOnSession", "HuntTold", "RunHistory", "Selection", "SendReports", "SendNpcNotes", "InstallId",
    };

    private static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly Configuration config;
    private readonly IChatGui chat;
    private readonly IObjectTable objects;
    private readonly ICondition condition;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly System.Diagnostics.Stopwatch every = System.Diagnostics.Stopwatch.StartNew();
    private string warned = string.Empty;

    public Extras(IDalamudPluginInterface pluginInterface, Configuration config, IChatGui chat, IObjectTable objects,
        ICondition condition, IDataManager data, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.config = config;
        this.chat = chat;
        this.objects = objects;
        this.condition = condition;
        this.data = data;
        this.log = log;
        chat.ChatMessage += OnChat;
    }

    public void Dispose() => chat.ChatMessage -= OnChat;

    /// <summary>Stops everything; set up by the plugin.</summary>
    public Action? StopRuns { get; set; }

    /// <summary>What is missing for a run, as the Setup page sees it.</summary>
    public Func<List<SetupCheck.Line>>? Check { get; set; }

    private void OnChat(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        // Only the fact that one came: nothing of what it says is kept.
        if (config.TellSound && message.LogKind == XivChatType.TellIncoming)
            Sound();
    }

    private static void Sound() => UIGlobals.PlayChatSoundEffect(6);

    /// <summary>An alarm of yours going off.</summary>
    public void Alarm(string text)
    {
        chat.Say(text);
        if (config.AlarmSound)
            Sound();
    }

    /// <summary>A run has just begun: say what would stop it working.</summary>
    public void Started(bool fates)
    {
        var missing = (Check?.Invoke() ?? new()).Where(l => !l.Ok && l.Title is "vnavmesh" or "MappingTheRealm" or "Combat plugin" or "Zone mesh")
            .Select(l => $"{l.Title}: {l.Detail}").ToList();
        if (fates && !pluginInterface.InstalledPlugins.Any(p => p.InternalName == "TextAdvance" && p.IsLoaded))
            missing.Add("TextAdvance isn't loaded, so talking and hand-ins are up to you.");
        foreach (var line in missing)
            chat.Say(line);
        warned = string.Empty;
    }

    /// <summary>Called while something is running.</summary>
    public unsafe void Running(string problem)
    {
        if (problem.Length > 0 && problem != warned)
        {
            warned = problem;
            if (config.RunSound)
                Sound();
            log.Information("[Alert] {0}", problem);
        }

        if (every.ElapsedMilliseconds < 5000 || objects.LocalPlayer is not { } player)
            return;

        every.Restart();
        var inventory = InventoryManager.Instance();
        if (config.GearStopPercent > 0 && inventory != null && !condition[ConditionFlag.InCombat])
        {
            var gear = inventory->GetInventoryContainer(InventoryType.EquippedItems);
            for (var i = 0; gear != null && i < gear->Size; i++)
            {
                var slot = gear->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0 || slot->Condition / 300 >= config.GearStopPercent)
                    continue;

                chat.Say($"Stopped: your gear is below {config.GearStopPercent}%. Repair it first.");
                if (config.RunSound)
                    Sound();
                StopRuns?.Invoke();
                return;
            }
        }

        // Status 48 is Well Fed.
        if (config.FoodItem != 0 && !condition[ConditionFlag.InCombat] && !condition[ConditionFlag.Mounted]
            && !condition[ConditionFlag.Casting] && !player.StatusList.Any(s => s.StatusId == 48))
        {
            var agent = AgentInventoryContext.Instance();
            if (agent == null)
                return;
            var item = inventory != null && inventory->GetInventoryItemCount(config.FoodItem, true) > 0
                ? config.FoodItem + 1_000_000 : config.FoodItem;
            if (inventory != null && inventory->GetInventoryItemCount(config.FoodItem, item > 1_000_000) > 0)
            {
                agent->UseItem(item);
                log.Information("[Food] Ate item {0}.", config.FoodItem);
            }
        }
    }

    /// <summary>A run has ended with these lines to say about it.</summary>
    public void Ended(List<string> lines, string kind)
    {
        var summary = string.Join(" \u00b7 ", lines);
        config.RunHistory.Insert(0, new RunRecord { At = DateTime.Now, Summary = summary, Kind = kind });
        if (config.RunHistory.Count > 30)
            config.RunHistory.RemoveRange(30, config.RunHistory.Count - 30);
        pluginInterface.SavePluginConfig(config);
        if (config.RunSound)
            Sound();
        Ping($"Will-o-Lantern run finished: {summary}");
    }

    private async void Ping(string text)
    {
        var address = config.DiscordWebhook.Trim();
        if (!address.StartsWith("https://discord.com/api/webhooks/", StringComparison.Ordinal))
            return;

        try
        {
            var body = JsonConvert.SerializeObject(new { content = text, allowed_mentions = new { parse = Array.Empty<string>() } });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var reply = await Web.PostAsync(address, content);
            if (!reply.IsSuccessStatusCode)
                log.Information("[Alert] Discord refused the ping: {0}.", (int)reply.StatusCode);
        }
        catch (Exception ex)
        {
            // The address is a secret, so the error's own words stay out of the log.
            log.Information("[Alert] The Discord ping didn't go through ({0}).", ex.GetType().Name);
        }
    }

    /// <summary>Takes names out of a log line; set up by the plugin.</summary>
    public Func<string, string?> Clean { get; set; } = line => line;

    /// <summary>Lantern's recent log lines, for a bug report.</summary>
    public string Report()
    {
        try
        {
            var root = pluginInterface.ConfigDirectory.Parent?.Parent?.FullName ?? string.Empty;
            using var stream = new FileStream(Path.Combine(root, "dalamud.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Seek(Math.Max(0, stream.Length - 2_000_000), SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            var lines = reader.ReadToEnd().Split('\n').Where(l => l.Contains("[WillOLantern]")).TakeLast(250)
                .Select(Clean).OfType<string>();
            return $"Will-o-Lantern {UpdateChecker.Shown}\n" + string.Join("\n", lines);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not read the log.");
            return "The log could not be read.";
        }
    }

    public string Export()
    {
        var all = JObject.FromObject(config);
        foreach (var name in Private)
            all.Remove(name);
        return Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(all.ToString(Formatting.None)));
    }

    public string Import(string code)
    {
        try
        {
            code = code.Trim();
            if (!code.StartsWith(Prefix, StringComparison.Ordinal))
                return "That isn't a settings code.";

            var all = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(code[Prefix.Length..])));
            foreach (var name in Private)
                all.Remove(name);
            all.Remove("Version");
            using var reader = all.CreateReader();
            JsonSerializer.Create(new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })
                .Populate(reader, config);
            pluginInterface.SavePluginConfig(config);
            log.Information("[Settings] Imported from a code.");
            return "Imported. Reload the plugin to apply all of it.";
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Settings code could not be read.");
            return "That code could not be read.";
        }
    }

    private Dictionary<uint, ushort>? gathered;
    private Dictionary<uint, uint>? fished;

    /// <summary>Whether this is a fish you have never caught, or something you have never gathered.</summary>
    public unsafe bool IsNew(uint item)
    {
        gathered ??= data.GetExcelSheet<GatheringItem>().Where(g => g.Item.RowId is > 0 and < 1_000_000 && g.RowId <= ushort.MaxValue)
            .GroupBy(g => g.Item.RowId).ToDictionary(g => g.Key, g => (ushort)g.First().RowId);
        fished ??= data.GetExcelSheet<FishParameter>().Where(f => f.Item.RowId > 0)
            .GroupBy(f => f.Item.RowId).ToDictionary(g => g.Key, g => g.First().RowId);
        if (gathered.TryGetValue(item, out var node))
            return !QuestManager.IsGatheringItemGathered(node);

        var state = PlayerState.Instance();
        return state != null && fished.TryGetValue(item, out var fish) && !state->IsFishCaught(fish);
    }
}
