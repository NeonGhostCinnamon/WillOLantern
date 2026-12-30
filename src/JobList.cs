using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;

namespace MapSidebar;

public sealed partial class MapSidebarWindow
{
    // A job waiting its turn. One that doesn't take itself to its zone is teleported there first.
    private sealed record Queued(string Label, uint Zone, bool Travels, Action Run);

    private readonly List<Queued> jobs = new();
    private Queued? offered;
    private bool startingListed;
    private DateTime jobsIdleSince, jobsQuietSince;
    private Vector3 jobsSpot;

    /// <summary>Set while the windows are drawn: only something you pressed is offered a place on the list.</summary>
    public bool Drawing { get; set; }

    private bool Occupied => farm.Name != null || gather.Active || fish.Active || Fates.Active || Patrol.Active || repairing.Active || attune.Active
        || Handing || awaiting != null || choices.Count > 0 || travel != null || errand != null || boards != null || askedQuestionable;

    // True when the job is held back to be asked about, because something else is running.
    private bool Offer(string label, Action run, uint zone = 0, bool travels = false)
    {
        if (!Drawing || startingListed || Manual || !Occupied)
            return false;

        var job = new Queued(label, zone == 0 ? clientState.TerritoryType : zone, travels, run);
        if (queueDirect)
            Add(job);
        else
            offered = job;
        return true;
    }

    private void Add(Queued job)
    {
        jobs.Add(job);
        jobsIdleSince = jobsQuietSince = DateTime.UtcNow;
        log.Information("[List] Added {0} ({1} waiting).", job.Label, jobs.Count);
    }

    private void RunListed(Queued job)
    {
        startingListed = true;
        try
        {
            log.Information("[List] Starting {0} ({1} still waiting).", job.Label, jobs.Count);
            if (!job.Travels && job.Zone != clientState.TerritoryType)
                GoDo(job.Zone, job.Run);
            else
                job.Run();
        }
        finally
        {
            startingListed = false;
        }
    }

    /// <summary>Stop, from you or a duty: what was waiting goes too.</summary>
    public void ClearJobs()
    {
        if (jobs.Count > 0)
            log.Information("[List] Cleared {0} waiting jobs.", jobs.Count);
        jobs.Clear();
        offered = null;
    }

    private DateTime stoppedSince;

    // "Stopped." has said its piece after a few seconds, and the window goes back to how it usually is.
    private void FadeStopped()
    {
        if (navStatus != "Stopped.")
            stoppedSince = default;
        else if (stoppedSince == default)
            stoppedSince = DateTime.UtcNow;
        else if (DateTime.UtcNow - stoppedSince > TimeSpan.FromSeconds(3))
            navStatus = string.Empty;
    }

    // Starts the next job once nothing has been going for a moment.
    private void JobListTick()
    {
        if (jobs.Count == 0)
            return;

        if (Manual)
        {
            ClearJobs();
            return;
        }

        var now = DateTime.UtcNow;
        // A hunt with no end would hold the list up, so it takes your kills per favourite.
        if (farm.Name != null && farm.Goal == 0 && !farm.HasLimits)
            farm.Goal = farm.Progress + config.FavouriteKills;

        // Another plugin doesn't say when it's done: quiet for long enough is taken as finished.
        if (Handing && objectTable.LocalPlayer is { } player)
        {
            if (Working() || Vector3.Distance(player.Position, jobsSpot) > 1f)
            {
                jobsSpot = player.Position;
                jobsQuietSince = now;
            }
            else if (now - jobsQuietSince > TimeSpan.FromMinutes(config.AutoToggleIdleMinutes))
            {
                log.Information("[List] Nothing done by the other plugin for {0} minutes; moving on.", config.AutoToggleIdleMinutes);
                StopAll();
            }
        }
        else
        {
            jobsQuietSince = now;
        }

        if (Occupied || condition[ConditionFlag.InCombat] || condition[ConditionFlag.Gathering]
            || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.Casting])
        {
            jobsIdleSince = now;
            return;
        }

        if (now - jobsIdleSince < TimeSpan.FromSeconds(3))
            return;

        if (config.StopWhenBagsFull && SessionStats.BagsFull())
        {
            ClearJobs();
            navStatus = "The list stopped: your bags are full.";
            return;
        }

        var next = jobs[0];
        jobs.RemoveAt(0);
        jobsIdleSince = now;
        RunListed(next);
    }

    /// <summary>The question put when you press a job while another is running.</summary>
    public void DrawJobOffer()
    {
        if (offered is not { } job)
            return;

        using var theme = Theme.Scope();
        var width = 220f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowPos(ImGui.GetMousePos(), ImGuiCond.Appearing);
        ImGui.SetNextWindowFocus();
        if (ImGui.Begin("Add a job##lanternjobs", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.TextUnformatted(job.Label);
            if (Theme.Button("Add to the list##job", new Vector2(width, 0f), on: true))
            {
                Add(job);
                offered = null;
            }

            if (Theme.Button("Do it now instead##job", new Vector2(width, 0f)))
            {
                offered = null;
                RunListed(job);
            }

            if (Theme.Button("Cancel##job", new Vector2(width, 0f)) || ImGui.IsKeyPressed(ImGuiKey.Escape))
                offered = null;
        }

        ImGui.End();
    }

    private string CurrentJob() => farm.Name != null ? $"Hunting {farm.Name}"
        : gather.Active ? "Gathering"
        : fish.Active ? "Fishing"
        : Fates.Active ? "FATEs"
        : Handing ? "With another plugin"
        : repairing.Active ? "Repairing"
        : travel != null || errand != null ? "Travelling"
        : Occupied ? "Working" : "Starting the next one\u2026";

    private string panelAbout = string.Empty, panelProblem = string.Empty;
    private readonly float[] panelCardHigh = new float[4];
    private bool queueDirect;

    private static float CardPad => 8f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;

    // A boxed part of the job window. The farm's own cards split the draw list, which can't be nested, so the
    // background goes down first, at the height the card came to last frame.
    private (Vector2 Start, float Width) PanelCardOpen(int which, string label)
    {
        ImGui.Dummy(new Vector2(0f, CardPad / 3f));
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        if (panelCardHigh[which] > 0f)
            ImGui.GetWindowDrawList().AddRectFilled(start, start + new Vector2(width, panelCardHigh[which]),
                ImGui.GetColorU32(Looks.Card), CardPad);
        ImGui.Dummy(new Vector2(0f, CardPad / 3f));
        ImGui.Indent(CardPad);
        Narrow(CardPad);
        if (label.Length > 0)
            ImGui.TextColored(PanelMuted, label.ToUpperInvariant());
        return (start, width);
    }

    private void PanelCardClose(int which, (Vector2 Start, float Width) card)
    {
        Narrow(-CardPad);
        ImGui.Unindent(CardPad);
        ImGui.Dummy(new Vector2(0f, CardPad / 2f));
        panelCardHigh[which] = ImGui.GetItemRectMax().Y - card.Start.Y;
    }

    // What the job is on, in the heading font, with how far along at the right.
    private void DrawNowTitle()
    {
        var (got, of) = gather.Active && gather.Wanted != 0 ? (gather.Got, gather.Amount)
            : fish.Active && fish.Wanted != 0 ? (fish.Got, fish.Amount) : (0, 0);
        var count = of > 0 ? $"{got} / {of}" : string.Empty;
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        if (panelAbout.Length > 0)
            using (settings.SidebarFont.Available ? settings.SidebarFont.Push() : null)
                PanelLine(panelAbout, PanelText, "status", "Status line", false, 0f);
        if (count.Length > 0)
        {
            ImGui.SameLine();
            var at = right - ImGui.CalcTextSize(count).X;
            if (ImGui.GetCursorPosX() > at)
                ImGui.NewLine();
            ImGui.SetCursorPosX(at);
            ImGui.TextColored(PanelMuted, count);
        }

        if (panelProblem.Length > 0)
            PanelLine(panelProblem, PanelText, "problem", "Warnings", false, 0f);
    }

    // A small centred line to click, for the things that shouldn't compete with the buttons.
    private bool PanelLink(string label)
    {
        var text = label.Split("##")[0];
        var size = ImGui.CalcTextSize(text);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max((ImGui.GetContentRegionAvail().X - size.X) / 2f, 0f));
        var at = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(label, size);
        var over = ImGui.IsItemHovered();
        ImGui.GetWindowDrawList().AddText(at, ImGui.GetColorU32(over ? PanelAccent : PanelMuted), text);
        return clicked;
    }

    private bool PanelRunning => farm.Name != null || gather.Active || fish.Active || Fates.Active || attune.Active || Patrol.Active || Handing;

    private void SetPanelSmall(bool small)
    {
        config.PanelSmall = small;
        saveConfig();
        log.Information("[Lists] Job window {0}.", small ? "made small" : "full size");
    }

    // The job window folded down: what it's on, pause, stop and grow, a bar, and what comes next.
    private void DrawSmallPanel(List<List<MapEntity>> ticked)
    {
        // The full window notices a walk has ended as it draws; small, it's noticed here.
        if (movingGroup != null && !movePaused && !gather.Active && !navigation.Busy)
            movingGroup = null;

        var running = PanelRunning;
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var size = 22f * scale;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var name = Fates.Active ? Fates.Name ?? "FATE"
            : farm.Name ?? (gather.Active ? gather.Wanted == 0 ? "Nodes" : ItemName(gather.Wanted)
            : fish.Active ? ItemName(fish.Wanted)
            : attune.Active ? "Attuning"
            : Patrol.Active ? "Walking spawns"
            : Handing ? "Handed over"
            : movingGroup != null ? "Moving" : "Lantern");
        var canPause = farm.Name != null || gather.Active || fish.Active || Fates.Active || attune.Active;
        var paused = Fates.Active ? Fates.Paused : farm.Name != null ? farm.Paused : gather.Active ? gather.Paused
            : fish.Active ? fish.Paused : attune.Paused;
        var buttons = 1 + (canPause ? 1 : 0) + (running ? 1 : 0);
        var wide = (buttons * size) + ((buttons - 1) * gap);

        var top = ImGui.GetCursorPos();
        var at = ImGui.GetCursorScreenPos();
        var room = Math.Max(ImGui.GetContentRegionAvail().X - wide - gap, 1f);
        ImGui.PushClipRect(at, at + new Vector2(room, size), true);
        using (settings.SidebarFont.Available ? settings.SidebarFont.Push() : null)
            ImGui.TextColored(paused ? PanelMuted : PanelText, name);
        ImGui.PopClipRect();
        if (ImGui.IsItemHovered())
            Hint.Text(paused ? $"{name} (paused)" : name);

        ImGui.SetCursorPos(new Vector2(ImGui.GetWindowContentRegionMax().X - wide, top.Y));
        if (canPause)
        {
            if (Theme.AccentIcon("##smallpause", paused ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, PanelText, PanelAccent, size))
                TogglePause(paused);
            if (ImGui.IsItemHovered())
                Hint.Text(paused ? "Resume" : "Pause");
            ImGui.SameLine();
        }

        if (running)
        {
            if (Theme.AccentIcon("##smallstop", FontAwesomeIcon.Stop, PanelText, PanelAccent, size))
            {
                ClearJobs();
                stoppedHere = true;
                StopAll();
            }

            if (ImGui.IsItemHovered())
                Hint.Text("Stop");
            ImGui.SameLine();
        }

        if (Theme.AccentIcon("##smallgrow", FontAwesomeIcon.Plus, PanelText, PanelAccent, size))
            SetPanelSmall(false);
        if (ImGui.IsItemHovered())
            Hint.Text("Full window");
        ImGui.SetCursorPos(new Vector2(top.X, top.Y + size + (4f * scale)));

        // Nothing running: just what you can start, or the buttons for a walk under way.
        if (!running)
        {
            if (movingGroup != null || repairing.Active)
                DrawPanelControls();
            else if (ticked.Count > 0)
                DrawPanelActions(ticked);
            return;
        }

        var count = string.Empty;
        if (Fates.Active)
        {
            Bar(Fates.Progress, 100);
            count = $"{Fates.Progress}%";
        }
        else if (farm.Name != null)
        {
            var each = farm.PerMonster.ToList();
            var (done, of) = farm.Goal > 0 ? (farm.Progress, farm.Goal)
                : each.Count > 0 && each.All(m => m.Limit > 0) ? (each.Sum(m => Math.Min(m.Have, m.Limit)), each.Sum(m => m.Limit))
                : (0, 0);
            if (of > 0)
                Bar(done, of);
            count = of > 0 ? $"{done} / {of}" : $"{farm.Kills} kills";
        }
        else if (gather.Active && gather.Wanted != 0 || fish.Active && fish.Wanted != 0)
        {
            var (got, of) = gather.Active ? (gather.Got, gather.Amount) : (fish.Got, fish.Amount);
            Bar(got, of);
            count = $"{got} / {of}";
        }

        var next = gather.Active && gather.Next != 0 ? ItemTitle(gather.Next) : jobs.Count > 0 ? jobs[0].Label : string.Empty;
        if (count.Length > 0)
            ImGui.TextColored(PanelMuted, count);
        if (next.Length > 0)
        {
            var text = $"then {next}";
            var right = ImGui.GetWindowContentRegionMax().X - ImGui.CalcTextSize(text).X;
            if (count.Length > 0)
            {
                ImGui.SameLine();
                if (ImGui.GetCursorPosX() > right)
                    ImGui.NewLine();
                ImGui.SetCursorPosX(Math.Max(right, ImGui.GetCursorPosX()));
            }

            ImGui.TextColored(PanelMuted, text);
        }

        var problem = Fates.Active ? Fates.Problem : farm.Name != null ? farm.Problem : gather.Active ? gather.Problem
            : fish.Active ? fish.Problem : Handing ? stuckReason : string.Empty;
        if (problem.Length > 0)
            Theme.Wrapped(problem, PanelText);
    }

    // Under the running job: what comes after it, in order, then buttons that add what's ticked.
    private void DrawNextJobs(List<List<MapEntity>> ticked)
    {
        if (Manual)
            return;

        var card = PanelCardOpen(1, "Up next");
        var sameRun = gather.Active && gather.Next != 0;
        if (sameRun)
        {
            Theme.Wrapped(ItemTitle(gather.Next), PanelText);
            Theme.Wrapped("Same run", PanelMuted);
        }

        DrawQueuedRows();
        if (!sameRun && jobs.Count == 0)
            Theme.Wrapped(ticked.Count > 0 ? "Nothing yet." : "Tick something in the list to add it here.", PanelMuted);

        var monsters = Ticked(EntityCategory.Monster, EntityCategory.HuntMark);
        var nodes = Ticked(EntityCategory.Mining, EntityCategory.Botany);
        var fates = Ticked(EntityCategory.Fate, EntityCategory.Fate);
        var spot = InOrder().FirstOrDefault(k => groupedEntities.TryGetValue(k, out var g)
            && g[0].Category == EntityCategory.Fishing && wants.TryGetValue(k, out var w) && w.Items.Count > 0);
        int Groups(params EntityCategory[] kinds) => ticked.Count(g => kinds.Contains(g[0].Category));
        // What the running farm already has is not something to add after it.
        var hunting = farm.Name == null ? new HashSet<string>()
            : farm.PerMonster.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = monsters.Where(e => !hunting.Contains(e.Name)).ToList();
        if (fresh.Count > 0)
            AddButton($"+ Hunt ticked ({fresh.Select(e => e.GroupKey).Distinct().Count()})", () => StartFarm(fresh));
        if (nodes.Count > 0)
            AddButton($"+ Gather ticked ({Groups(EntityCategory.Mining, EntityCategory.Botany)})", () =>
            {
                var items = InOrder().Where(k => wants.ContainsKey(k) && nodes.Any(n => n.GroupKey == k))
                    .SelectMany(k => wants[k].Items).Distinct().ToList();
                if (items.Count == 0)
                    StartGather(nodes);
                else
                    StartGather(nodes, items, config.GatherAmount);
            });
        if (fates.Count > 0)
            AddButton($"+ FATE ticked ({Groups(EntityCategory.Fate)})", () => StartFate(fates));
        if (spot != null)
            AddButton("+ Fish ticked", () =>
            {
                var group = groupedEntities[spot];
                StartFish(group[0], ItemsAt(group).Where(wants[spot].Items.Contains).ToList(), wants[spot].Amount);
            });

        if (selectedGroups.Count > 0)
        {
            var pick = PanelLink($"Unselect ({selectedGroups.Count})##panelunselect");
            Tip("Pick ticked entries to take off the list.");
            if (pick)
                ImGui.OpenPopup("##unselect");
        }
        DrawUnselectList();
        PanelCardClose(1, card);
    }

    private void AddButton(string label, Action start)
    {
        var add = Theme.Button($"{label}##addjob", new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        Tip("Add to the queue, to start after what's running.");
        if (!add)
            return;

        queueDirect = true;
        try
        {
            start();
        }
        finally
        {
            queueDirect = false;
        }
    }

    // Above the categories: what's running and what comes after it.
    private void DrawJobList()
    {
        if (jobs.Count == 0)
            return;

        var now = farm.Name != null && farm.Goal > 0 ? $"Now \u00b7 {farm.Progress} of {farm.Goal}" : "Now";
        Theme.Wrapped($"{CurrentJob()}\n{now}", Theme.Pink);
        DrawQueuedRows();
        if (Theme.SmallButton("Clear list##jobs"))
            ClearJobs();
        ImGui.Separator();
    }

    private void DrawQueuedRows()
    {
        var move = -1;
        var by = 0;
        var gone = -1;
        for (var i = 0; i < jobs.Count; i++)
        {
            Theme.Wrapped($"{jobs[i].Label}\n{(i == 0 ? "Next" : "Then")} \u00b7 {ZoneName(jobs[i].Zone)}", Theme.Text);
            ImGui.BeginDisabled(i == 0);
            if (ImGui.ArrowButton($"##jobup{i}", ImGuiDir.Up))
                (move, by) = (i, -1);
            Tip("Do this one sooner.");
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(i == jobs.Count - 1);
            if (ImGui.ArrowButton($"##jobdown{i}", ImGuiDir.Down))
                (move, by) = (i, 1);
            Tip("Do this one later.");
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (Theme.SmallButton($"\u00d7##jobgone{i}"))
                gone = i;
            Tip("Remove from the queue.");
        }

        if (move >= 0)
            (jobs[move], jobs[move + by]) = (jobs[move + by], jobs[move]);
        if (gone >= 0)
            jobs.RemoveAt(gone);
    }
}
