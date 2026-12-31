using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MapSidebar;

/// <summary>Takes anything about who is playing out of log lines before they leave the game.</summary>
public static class ReportText
{
    // Lines that carry words you typed yourself: set, theme and holiday names, and chat commands.
    private static readonly Regex Typed = new(@"\[Sets\]|\[Settings\] (Made|Deleted|Saved|Using|Theme) |\[Handoff\] (Sent '|Henchman )|Timer added:");
    // The date and time zone say where you are; the time of day is enough.
    private static readonly Regex Stamp = new(@"^\d{4}-\d\d-\d\d (\d\d:\d\d:\d\d)\.\d+ [+-]\d\d:\d\d ");
    private static readonly Regex Home = new(@"[A-Za-z]:[\\/]Users[\\/][^\\/\r\n]+");
    private static readonly Regex AtWorld = new(@"@[A-Z][a-z]+\b");

    /// <summary>The line as it may be sent, or null if it should be left out altogether.</summary>
    public static string? Clean(string line, IEnumerable<string> players, IEnumerable<string> words, Regex? worlds = null)
    {
        if (Typed.IsMatch(line))
            return null;

        line = Stamp.Replace(line.TrimEnd('\r'), "$1 ");
        line = Home.Replace(line, "~");
        // Longest first, so one name inside another doesn't leave half of it behind.
        foreach (var name in players.Where(n => n.Length > 2).OrderByDescending(n => n.Length))
            line = line.Replace(name, "<player>", StringComparison.OrdinalIgnoreCase);
        line = AtWorld.Replace(line, "@<world>");
        // Every world and data centre, not only yours.
        if (worlds != null)
            line = worlds.Replace(line, "<world>");
        // Your world and Free Company tag: whole words only, as some are also ordinary parts of words.
        foreach (var word in words.Where(w => w.Length > 1))
            line = Regex.Replace(line, $@"(?<!\w){Regex.Escape(word)}(?!\w)", "<hidden>");
        return line;
    }
}
