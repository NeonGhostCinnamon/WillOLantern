using System;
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
    public Version? Newer { get; private set; }

    public string Status { get; private set; } = string.Empty;

    // Chat is written from the game's own thread.
    public void Tick()
    {
        if (!toTell)
            return;

        toTell = false;
        chat.Say($"Version {Newer} is available. Update it in the plugin installer.");
    }

    public async Task Check()
    {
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
                Status = Newer != null ? $"Version {Newer} is available. Update it in the Dalamud plugin installer."
                    : "You have the latest version.";
                toTell = Newer != null && config.UpdateChatNotice;
                log.Information("[Settings] Update check: {0}", Status);
                return;
            }

            Status = "That list doesn't include Will-o-Lantern.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Status = "Nothing has been published on GitHub yet.";
            log.Information("[Settings] Update check: {0}", Status);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Update check failed.");
            Status = "Could not check: " + ex.Message;
        }
    }
}
