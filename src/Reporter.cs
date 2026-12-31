using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;

namespace MapSidebar;

/// <summary>
/// Follows Lantern's own lines in Dalamud's log. When a warning or error turns up, and sending is switched on,
/// it goes to the report server with the lines before it. Names are taken out first.
/// </summary>
public sealed class Reporter : IDisposable
{
    // The report server's address, ending in /report. Empty would hide the settings.
    private const string Address = "https://willo-reports.willoplugins.workers.dev/report";

    private const int KeptLines = 250;
    private const int LinesBefore = 60;
    private const int MostChars = 30_000;
    private const int MostASession = 10;

    private static readonly Regex Entry = new(@"^\d{4}-\d\d-\d\d [\d:.]+ [+-]\d\d:\d\d \[(\w{3})\] ");
    private static readonly Regex Digits = new(@"\d+");
    // Lines about which NPCs are where, gathered up for the daily summary.
    private static readonly Regex AboutNpcs = new(@"\[WillOLantern\] (\[NpcCheck\] |\[Lists\] .*(Saw |isn't at their spot|left the list|marked unsure|: showing ))");

    private readonly Configuration config;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly string path;
    private readonly HttpClient web = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly CancellationTokenSource closing = new();

    // Everyone seen since loading, kept in memory only, to be struck out of anything sent.
    private readonly HashSet<string> players = new();
    private readonly HashSet<string> words = new();
    private readonly Regex? worlds;
    private readonly object gate = new();
    private readonly Queue<string> recent = new();
    private readonly HashSet<string> sent = new();
    private readonly HashSet<string> npcSeen = new();
    private readonly List<string> npcWaiting = new();
    private long npcSentAt = Environment.TickCount64;
    private long position;
    private long? countedAt;
    private bool ours;
    private long lookedAt;
    private long readAt;
    private Task reading = Task.CompletedTask;

    public Reporter(IDalamudPluginInterface pluginInterface, Configuration config, IObjectTable objects, IDataManager data, IPluginLog log)
    {
        this.config = config;
        this.objects = objects;
        this.log = log;
        var names = data.GetExcelSheet<World>().Where(w => w.IsPublic).Select(w => w.Name.ExtractText())
            .Concat(data.GetExcelSheet<WorldDCGroupType>().Select(d => d.Name.ExtractText()))
            .Where(n => n.Length > 2).Distinct().Select(Regex.Escape).ToList();
        if (names.Count > 0)
            worlds = new Regex($@"(?<!\w)(?:{string.Join("|", names)})(?!\w)");
        // Random, and nothing to do with the character or the account.
        if (config.InstallId.Length != 32)
        {
            config.InstallId = Guid.NewGuid().ToString("N");
            pluginInterface.SavePluginConfig(config);
        }

        var root = pluginInterface.ConfigDirectory.Parent?.Parent?.FullName ?? string.Empty;
        path = Path.Combine(root, "dalamud.log");
        // Only what happens from now on: earlier sessions may name people who can't be recognised any more.
        var file = new FileInfo(path);
        position = file.Exists ? file.Length : 0;
    }

    public static bool Available => Address.Length > 0;

    /// <summary>How the last report sent by hand went.</summary>
    public string Note { get; private set; } = string.Empty;

    /// <summary>Called every frame, on the game's thread.</summary>
    public void Tick()
    {
        var now = Environment.TickCount64;
        if (now - lookedAt > 2000)
        {
            lookedAt = now;
            Look();
        }

        if (Available && (countedAt == null || now - countedAt >= 600_000))
        {
            countedAt = now;
            _ = Post("here", new { plugin = "WillOLantern", id = config.InstallId });
        }

        if (now - readAt < 15_000 || !reading.IsCompleted)
            return;

        readAt = now;
        reading = Task.Run(Read);
    }

    private void Look()
    {
        var me = objects.LocalPlayer;
        lock (gate)
        {
            foreach (var player in objects.OfType<IPlayerCharacter>())
                players.Add(player.Name.TextValue);
            if (me == null)
                return;

            words.Add(me.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty);
            words.Add(me.CurrentWorld.ValueNullable?.Name.ExtractText() ?? string.Empty);
            words.Add(me.CompanyTag.TextValue);
        }
    }

    /// <summary>A line with everything about who is playing taken out, or null to leave it out.</summary>
    public string? Clean(string line)
    {
        lock (gate)
            return ReportText.Clean(line, players, words, worlds);
    }

    private void Read()
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < position)
                position = 0;
            // A burst bigger than this is cut to its newest part.
            if (stream.Length - position > 2_000_000)
                position = stream.Length - 2_000_000;
            stream.Seek(position, SeekOrigin.Begin);
            var bytes = new byte[stream.Length - position];
            var read = stream.ReadAtLeast(bytes, bytes.Length, false);
            // Whole lines only; the rest is picked up next time.
            var end = Array.LastIndexOf(bytes, (byte)'\n', Math.Max(read - 1, 0), read);
            if (end < 0)
            {
                SendNpcs();
                return;
            }

            position += end + 1;
            string? problem = null;
            foreach (var line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n'))
            {
                // Lines without a time belong to the entry above, such as an error's trace.
                var entry = Entry.Match(line);
                if (entry.Success)
                    ours = line.Contains("[WillOLantern]");
                if (!ours || Clean(line) is not { } clean)
                    continue;

                lock (gate)
                {
                    recent.Enqueue(clean);
                    while (recent.Count > KeptLines)
                        recent.Dequeue();
                }

                if (config.SendNpcNotes && entry.Success && AboutNpcs.Match(clean) is { Success: true } npc)
                {
                    // Without the time, and each thing once a session.
                    var said = clean[npc.Index..];
                    if (said.Length <= 300 && npcSeen.Count < 2000 && npcSeen.Add(said))
                        npcWaiting.Add(said["[WillOLantern] ".Length..]);
                }

                if (problem == null && entry.Success && entry.Groups[1].Value is "WRN" or "ERR" or "FTL")
                {
                    var words = clean[(clean.IndexOf("[WillOLantern]", StringComparison.Ordinal) + "[WillOLantern]".Length)..].Trim();
                    lock (gate)
                        trouble = string.Join("\n", recent.TakeLast(LinesBefore));
                    // Each kind of problem goes once a session.
                    if (config.SendReports && Available && sent.Count < MostASession && sent.Add(Digits.Replace(words, "#")))
                        problem = words;
                }
            }

            if (problem != null)
                _ = Send("problem", problem, LinesBefore);
            SendNpcs();
        }
        catch (Exception ex)
        {
            // Information, not a warning, so a failure here can't set off a report of its own.
            log.Information("[Reports] Could not read the log ({0}).", ex.GetType().Name);
        }
    }

    // Every ten minutes; the server saves them up and posts everyone's together once a day.
    private void SendNpcs()
    {
        if (!config.SendNpcNotes || !Available || npcWaiting.Count == 0 || Environment.TickCount64 - npcSentAt < 600_000)
            return;

        npcSentAt = Environment.TickCount64;
        var lines = npcWaiting.Take(100).ToList();
        npcWaiting.RemoveRange(0, lines.Count);
        _ = Post("npc", new { plugin = "WillOLantern", lines });
    }

    private async Task Post(string where, object what)
    {
        try
        {
            using var content = new StringContent(JsonConvert.SerializeObject(what), Encoding.UTF8, "application/json");
            using var reply = await web.PostAsync(new Uri(new Uri(Address), where), content, closing.Token);
        }
        catch (Exception ex)
        {
            log.Information("[Reports] Could not send to {0} ({1}).", where, ex.GetType().Name);
        }
    }

    /// <summary>Sends the recent lines now, because you asked.</summary>
    // The lines around the last warning or error not yet reported; empty when there's none.
    private volatile string trouble = string.Empty;

    /// <summary>Lantern has logged a warning or error, so there is something to report.</summary>
    public bool HasProblem => trouble.Length > 0;

    public void SendNow(string bug)
    {
        var seen = trouble;
        if (seen.Length == 0)
            return;

        // Names typed into the description come out too.
        var said = Clean(bug.ReplaceLineEndings(" ").Trim()) ?? "(description left out: it looked like it held something private)";
        Note = "Sending...";
        // Catch up first, so the newest lines go too.
        reading = reading.ContinueWith(_ => Read(), TaskScheduler.Default);
        reading.ContinueWith(async _ =>
        {
            if (!await Send("manual", said, LinesBefore, seen))
            {
                Note = "That didn't go through. Try again in a minute.";
                return;
            }

            // One report for each problem, unless a newer one has come since.
            if (ReferenceEquals(trouble, seen))
                trouble = string.Empty;
            Note = "Sent. Thank you!";
        }, TaskScheduler.Default);
    }

    private async Task<bool> Send(string kind, string problem, int lines, string before = "")
    {
        try
        {
            string text;
            lock (gate)
                text = string.Join("\n", recent.TakeLast(lines));
            // What went wrong may have scrolled off since, so it goes along.
            if (before.Length > 0)
                text = $"{before}\n...\n{text}";
            if (text.Length > MostChars)
                text = text[^MostChars..];

            var body = JsonConvert.SerializeObject(new { plugin = "WillOLantern", version = UpdateChecker.Shown, id = config.InstallId, kind, problem, log = text });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var reply = await web.PostAsync(Address, content, closing.Token);
            log.Information("[Reports] Sent a {0} report: {1}.", kind, (int)reply.StatusCode);
            return reply.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            log.Information("[Reports] A report didn't go through ({0}).", ex.GetType().Name);
            return false;
        }
    }

    public void Dispose()
    {
        closing.Cancel();
        web.Dispose();
    }
}
