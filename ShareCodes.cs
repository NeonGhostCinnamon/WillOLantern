using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace MapSidebar;

/// <summary>A theme, holiday or saved set written as one line of text, to hand to someone else.</summary>
public static class ShareCodes
{
    // Far more than any of these needs; a code that unpacks to more is refused.
    private const int Longest = 64 * 1024;

    public sealed record SavedSet(string Name, string[] Keys);

    public static string Make(string kind, object value)
    {
        using var packed = new MemoryStream();
        using (var zip = new DeflateStream(packed, CompressionLevel.SmallestSize, true))
        {
            var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value));
            zip.Write(bytes, 0, bytes.Length);
        }

        return $"WOL-{kind}-{Convert.ToBase64String(packed.ToArray())}";
    }

    /// <summary>Null when the text isn't a whole code of that kind.</summary>
    public static T? Read<T>(string? code, string kind) where T : class
    {
        var start = $"WOL-{kind}-";
        code = code?.Trim();
        if (code == null || code.Length > Longest || !code.StartsWith(start, StringComparison.Ordinal))
            return null;

        try
        {
            using var zip = new DeflateStream(new MemoryStream(Convert.FromBase64String(code[start.Length..])), CompressionMode.Decompress);
            var buffer = new byte[Longest + 1];
            var length = zip.ReadAtLeast(buffer, buffer.Length, false);
            return length > Longest ? null : JsonConvert.DeserializeObject<T>(Encoding.UTF8.GetString(buffer, 0, length));
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private static string Short(string? name, string otherwise) =>
        string.IsNullOrWhiteSpace(name) ? otherwise : name.Trim()[..Math.Min(name.Trim().Length, 40)];

    // Images from someone else's computer aren't on this one.
    private static bool Shareable(string? icon) => icon != null && (icon.StartsWith("fa:") || icon.StartsWith("game:"));

    public static CustomHoliday Clean(CustomHoliday holiday)
    {
        holiday.Id = Guid.NewGuid().ToString("N");
        holiday.Name = Short(holiday.Name, "Shared holiday");
        (holiday.StartMonth, holiday.EndMonth) = (Math.Clamp(holiday.StartMonth, 1, 12), Math.Clamp(holiday.EndMonth, 1, 12));
        (holiday.StartDay, holiday.EndDay) = (Math.Clamp(holiday.StartDay, 1, 31), Math.Clamp(holiday.EndDay, 1, 31));
        (holiday.StartHour, holiday.EndHour) = (Math.Clamp(holiday.StartHour, 0, 23), Math.Clamp(holiday.EndHour, 0, 23));
        (holiday.StartMinute, holiday.EndMinute) = (Math.Clamp(holiday.StartMinute, 0, 59), Math.Clamp(holiday.EndMinute, 0, 59));
        holiday.Colours = (holiday.Colours ?? new()).Take(6).ToList();
        holiday.Icons = (holiday.Icons ?? new()).Where(Shareable).Take(20).ToList();
        return holiday;
    }

    public static CustomTheme Clean(CustomTheme theme)
    {
        theme.Name = Short(theme.Name, "Shared theme");
        return theme;
    }

    public static SavedSet Clean(SavedSet set) =>
        new(Short(set.Name, "Shared set"), (set.Keys ?? Array.Empty<string>()).Where(k => k is { Length: > 0 and < 200 }).Take(200).ToArray());
}
