using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>Reads the repository list on this plugin's GitHub and says whether it lists a newer version.</summary>
public sealed class UpdateChecker
{
    public const string Repository = "https://github.com/NeonGhostCinnamon/WillOLantern";
    public const string ListUrl = "https://raw.githubusercontent.com/NeonGhostCinnamon/WillOLantern/HEAD/repo.json";

    private readonly Configuration config;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private bool toTell;
    private long askedAt = Environment.TickCount64;
    private Version? told;

    public UpdateChecker(Configuration config, IChatGui chat, IPluginLog log)
    {
        this.config = config;
        this.chat = chat;
        this.log = log;
    }

    public static Version Current => typeof(UpdateChecker).Assembly.GetName().Version!;

    /// <summary>The version as released, without a trailing .0.</summary>
    public static string Shown => Current.ToString(Current.Revision > 0 ? 4 : 3);

    /// <summary>A newer version, once one has been found.</summary>
    public Version? Newer
    {
        get => Pretend ? new Version(Current.Major, Current.Minor, Math.Max(Current.Build, 0) + 1) : found;
        private set => found = value;
    }

    private Version? found;

    /// <summary>For trying out how an update is shown. Never saved.</summary>
    public bool Pretend { get; set; }

    public string Status { get; private set; } = string.Empty;

    private static string Where =>
        Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "WillOPatchwisp" && p.IsLoaded)
            ? "through Will-o-Patchwisp (/patchwisp)" : "in the plugin installer";

    // Chat is written from the game's own thread.
    public void Tick()
    {
        // Looked again every few minutes, so a release is noticed without restarting. It's one small file,
        // fetched off the game's thread.
        if (config.CheckForUpdates && Environment.TickCount64 - askedAt > 5 * 60 * 1000L)
            _ = Check();

        if (!toTell)
            return;

        toTell = false;
        chat.Say($"Version {Newer} is available. Update it {Where}.");
    }

    public async Task Check()
    {
        askedAt = Environment.TickCount64;
        var before = Status;
        Status = "Checking...";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WillOLantern");
            using var doc = JsonDocument.Parse(await http.GetStringAsync(ListUrl));
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.GetProperty("InternalName").GetString() != "WillOLantern")
                    continue;

                var latest = new Version(entry.GetProperty("AssemblyVersion").GetString()!);
                // "0.1.0" and "0.1.0.0" are the same version.
                var full = new Version(latest.Major, latest.Minor, Math.Max(latest.Build, 0), Math.Max(latest.Revision, 0));
                Newer = full > Current ? latest : null;
                Status = Newer != null ? $"Version {Newer} is available. Update it {Where}."
                    : "You have the latest version.";
                // Chat says it once for each version.
                toTell = Newer != null && config.UpdateChatNotice && !Newer.Equals(told);
                told = Newer;
                // Only said when the answer changes, or it would fill the log.
                if (Status != before)
                    log.Information("[Settings] Update check: {0}", Status);
                return;
            }

            Status = "That list doesn't include Will-o-Lantern.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Status = "Nothing has been published on GitHub yet.";
            if (Status != before)
                log.Information("[Settings] Update check: {0}", Status);
        }
        catch (Exception ex)
        {
            Status = "Could not check: " + ex.Message;
            if (Status != before)
                log.Warning(ex, "Update check failed.");
        }
    }
}
