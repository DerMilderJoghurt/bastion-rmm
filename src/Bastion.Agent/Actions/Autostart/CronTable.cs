using System.Text.RegularExpressions;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>
/// Eine Cron-Datei. Ausgeschaltete Zeilen bleiben als Kommentar mit eigener Markierung stehen, damit Bastion sie von anderen Kommentaren
/// unterscheiden und wieder einschalten kann.
/// </summary>
internal static partial class CronTable
{
    public const string Off = "#bastion-aus# ";

    /// <param name="Line">Zeile ohne Markierung.</param>
    /// <param name="User">Benutzer aus der Zeile, nur in Dateien des Systems.</param>
    /// <param name="Environment">Zuweisungen, die über der Zeile stehen, z. B. PATH.</param>
    internal sealed record Job(string Line, bool Enabled, string When, string? User, string Command, IReadOnlyDictionary<string, string> Environment);

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$")] private static partial Regex Assignment();
    [GeneratedRegex(@"^(?:(@[a-z]+)|((?:[0-9A-Za-z*/,\-~]+\s+){4}[0-9A-Za-z*/,\-~]+))\s+(\S.*)$")] private static partial Regex Entry();

    public static List<Job> Parse(string text, bool withUser)
    {
        var jobs = new List<Job>();
        var env = new Dictionary<string, string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            var enabled = !line.StartsWith(Off, StringComparison.Ordinal);
            if (!enabled) line = line[Off.Length..].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (Assignment().Match(line) is { Success: true } a) { env[a.Groups[1].Value] = a.Groups[2].Value.Trim().Trim('"', '\''); continue; }
            if (Entry().Match(line) is not { Success: true } m) continue;
            var (when, command, user) = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, m.Groups[3].Value, (string?)null);
            if (withUser)
            {
                var parts = command.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                (user, command) = (parts[0].TrimStart('-'), parts[1].Trim());
            }
            jobs.Add(new(line, enabled, Regex.Replace(when, @"\s+", " "), user, command, new Dictionary<string, string>(env)));
        }
        return jobs;
    }

    /// <summary>Schaltet genau diese Zeile um; null, wenn sie nicht mehr in der Datei steht.</summary>
    public static string? Switch(string text, string job, bool on)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r').Trim();
            var off = line.StartsWith(Off, StringComparison.Ordinal);
            if ((off ? line[Off.Length..].Trim() : line) != job || off != on) continue;
            lines[i] = on ? job : Off + job;
            return string.Join('\n', lines);
        }
        return null;
    }

    /// <summary>Ersetzt genau diese Zeile oder entfernt sie (null). Eine ausgeschaltete bleibt ausgeschaltet. null, wenn sie nicht mehr in der Datei steht.</summary>
    public static string? Replace(string text, string job, bool enabled, string? next)
    {
        var lines = text.Split('\n').ToList();
        var i = lines.FindIndex(l => l.TrimEnd('\r').Trim() is var line && (enabled ? line == job : line.StartsWith(Off, StringComparison.Ordinal) && line[Off.Length..].Trim() == job));
        if (i < 0) return null;
        if (next is null) lines.RemoveAt(i); else lines[i] = enabled ? next : Off + next;
        return string.Join('\n', lines);
    }

    /// <summary>Was die Shell bekommt. Nach einem % käme bei cron die Eingabe des Befehls, solche Zeilen startet Bastion nicht (null).</summary>
    public static string? ShellCommand(string command)
    {
        var plain = command.Replace(@"\%", "\u0001");
        return plain.Contains('%') ? null : plain.Replace('\u0001', '%');
    }

    private static readonly string[] Days = ["So", "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    /// <summary>Übliche Zeitpläne als Text, alles andere bleibt in der Schreibweise von cron.</summary>
    public static string Describe(string when)
    {
        switch (when)
        {
            case "@reboot": return "Beim Start des Geräts";
            case "@hourly": return "Stündlich";
            case "@daily" or "@midnight": return "Täglich um 00:00";
            case "@weekly": return "Wöchentlich: So um 00:00";
            case "@monthly": return "Monatlich am 1. um 00:00";
            case "@yearly" or "@annually": return "Jährlich am 1. Januar";
        }
        var f = when.Split(' ');
        if (f.Length != 5) return when;
        var (minute, hour, day, month, weekday) = (f[0], f[1], f[2], f[3], f[4]);
        if (month != "*") return when;
        if (day == "*" && weekday == "*")
        {
            if (hour == "*" && minute == "*") return "Jede Minute";
            if (hour == "*" && Every(minute) is { } m) return $"Alle {m} Minuten";
            if (hour == "*" && int.TryParse(minute, out var at)) return at == 0 ? "Stündlich" : $"Stündlich, Minute {at}";
            if (Every(hour) is { } h && int.TryParse(minute, out _)) return $"Alle {h} Stunden, Minute {minute}";
        }
        if (!int.TryParse(minute, out var mm) || !hour.Split(',').All(x => int.TryParse(x, out _))) return when;
        var time = "um " + string.Join(", ", hour.Split(',').Select(h => $"{int.Parse(h):00}:{mm:00}"));
        if (day == "*" && weekday == "*") return "Täglich " + time;
        if (day == "*" && weekday == "1-5") return "Mo–Fr " + time;
        if (day == "*" && weekday.Split(',').All(w => int.TryParse(w, out var n) && n is >= 0 and <= 7)) return $"Wöchentlich: {string.Join(", ", weekday.Split(',').Select(w => Days[int.Parse(w)]))} {time}";
        return weekday == "*" && day.Split(',').All(d => int.TryParse(d, out _)) ? $"Monatlich am {string.Join(", ", day.Split(',').Select(d => d + "."))} {time}" : when;

        static int? Every(string field) => field.StartsWith("*/", StringComparison.Ordinal) && int.TryParse(field[2..], out var n) && n > 1 ? n : null;
    }
}
