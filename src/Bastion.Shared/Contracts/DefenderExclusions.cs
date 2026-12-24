using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Auftrag für eine Ausnahme im Virenschutz von Windows (ab Agent 0.80.0).</summary>
/// <param name="Kind"><see cref="DefenderExclusions.Path"/>, <see cref="DefenderExclusions.Extension"/> oder <see cref="DefenderExclusions.Process"/>.</param>
public sealed record DefenderOrder(string Kind, string Value);

/// <summary>
/// Regeln für Ausnahmen in Microsoft Defender Antivirus, für Server und Agent gleich.
/// Platzhalter und Umgebungsvariablen: https://learn.microsoft.com/en-us/defender-endpoint/configure-extension-file-exclusions-microsoft-defender-antivirus
/// </summary>
public static partial class DefenderExclusions
{
    public const string Area = "sys.defender", Path = "path", Extension = "extension", Process = "process";
    public const int MaxLength = 1000, MaxWildcards = 6;

    public static string? Label(string? kind) => kind switch { Path => "Ordner oder Datei", Extension => "Dateiendung", Process => "Programm", _ => null };

    /// <summary>So, wie Defender es führt: ohne Anführungszeichen und bei Endungen ohne Punkt davor.</summary>
    public static string Clean(string? kind, string? value)
    {
        var text = (value ?? "").Trim().Trim('"').Trim();
        if (kind == Extension) return text.TrimStart('*').TrimStart('.');
        if (kind == Path) text = text.Replace('/', '\\');
        return kind == Path && text.Length > 3 && text.EndsWith('\\') ? text.TrimEnd('\\') : text;
    }

    /// <summary>Richtlinien führen Ausnahmen als „D:\Daten=0“.</summary>
    public static string WithoutValue(string entry) => entry.EndsWith("=0", StringComparison.Ordinal) ? entry[..^2] : entry;

    /// <summary>Warum sich eine Ausnahme nicht eintragen lässt; null = in Ordnung. Erwartet den Wert aus <see cref="Clean"/>.</summary>
    public static string? Error(string? kind, string value)
    {
        if (Label(kind) is null) return "Diese Art von Ausnahme gibt es nicht.";
        if (value.Length == 0) return kind == Extension ? "Die Dateiendung fehlt. Ein Stern allein geht nicht, das wären alle Dateien." : "Die Angabe fehlt.";
        if (value.Length > MaxLength) return $"Möglich sind höchstens {MaxLength} Zeichen.";
        if (value.Any(c => char.IsControl(c) || c is '<' or '>' or '|' or '"')) return "Diese Zeichen gehen nicht: < > | \"";
        if (kind == Extension) return Ending().IsMatch(value) ? value.All(c => c is '*' or '?') ? "Platzhalter allein gehen nicht, das wären alle Dateien." : null : "Bitte nur die Endung angeben, zum Beispiel „bak“.";
        if (value.Count(c => c is '*' or '?') > MaxWildcards) return $"Defender erlaubt höchstens {MaxWildcards} Platzhalter in einer Ausnahme.";
        if (value.Split('\\').Contains("..")) return "Der Pfad darf kein „..“ enthalten.";
        if (value[0] is '*' or '?' && value.Contains('\\')) return "Für den Laufwerksbuchstaben gehen keine Platzhalter.";
        if (kind == Process && !value.Contains('\\')) return Program().IsMatch(value) ? null : "Bitte den Namen des Programms mit Endung angeben, zum Beispiel „programm.exe“, oder den ganzen Pfad.";
        return Rooted().IsMatch(value) ? null : @"Bitte den ganzen Pfad angeben, zum Beispiel „D:\Daten“ oder „\\server\freigabe“.";
    }

    /// <summary>Worüber Schadsoftware gern kommt.</summary>
    /// <returns>Einschätzung und Farbe (bad, warn oder null).</returns>
    public static (string Text, string? Tone) Rate(string? kind, string value)
    {
        var n = value.Trim().Trim('"').TrimEnd('\\', '*').ToLowerInvariant();
        var last = n[(n.LastIndexOf('\\') + 1)..];
        if (kind == Extension) return n.TrimStart('.') is "exe" or "dll" or "ps1" or "bat" or "cmd" or "vbs" or "js" or "msi" or "scr" or "com" or "hta" or "sys" or "lnk" or "jar" ? ("Riskant: Programme und Skripte", "bad")
            : value.Contains('*') || value.Contains('?') ? ("Prüfen: Platzhalter in der Endung", "warn") : ("Unauffällig", null);
        if (kind == Path && (n.Length == 0 || Drive().IsMatch(n))) return ("Riskant: ganzes Laufwerk", "bad");
        if (kind == Path && Broad().IsMatch(n)) return ("Riskant: sehr großer Bereich", "bad");
        if (kind == Path && Personal().IsMatch(n)) return ("Prüfen: meint nicht den Benutzer, sondern das Systemkonto", "warn");
        if (kind == Path && Writable().IsMatch(n)) return ("Prüfen: Benutzer können dort schreiben", "warn");
        if (kind == Process && last is "powershell.exe" or "pwsh.exe" or "cmd.exe" or "wscript.exe" or "cscript.exe" or "mshta.exe" or "rundll32.exe" or "regsvr32.exe" or "explorer.exe" or "svchost.exe") return ("Riskant: startet beliebige Befehle", "bad");
        if (kind == Process && !n.Contains('\\')) return ("Prüfen: gilt für jeden Ordner", "warn");
        return ("Unauffällig", null);
    }

    private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    [GeneratedRegex(@"\A[\p{L}\p{N}_*?~#$!+\-.]{1,50}\z", Plain)] private static partial Regex Ending();
    [GeneratedRegex(@"\A[^\\/:]+\.[^\\/:.\s]{1,10}\z", Plain)] private static partial Regex Program();
    [GeneratedRegex(@"\A(?:[a-z]:\\|\\\\[^\\*?]+\\[^\\]+|%[a-z0-9_()]+%(?:\\|\z))[^:]*\z", Plain)] private static partial Regex Rooted();
    [GeneratedRegex(@"\A(?:[a-z]:|%systemdrive%)\z", Plain)] private static partial Regex Drive();
    [GeneratedRegex(@"\A(?:[a-z]:|%systemdrive%)\\(?:windows|users|programdata|program files(?: \(x86\))?|windows\\(?:temp|system32))\z|\A%(?:temp|tmp|windir|systemroot|public|programdata|allusersprofile|programfiles|programfiles\(x86\)|programw6432)%\z", Plain)] private static partial Regex Broad();
    [GeneratedRegex(@"\A%(?:userprofile|appdata|localappdata|temp|tmp|homepath|onedrive)%", Plain)] private static partial Regex Personal();
    [GeneratedRegex(@"\\(?:temp|tmp|downloads)\z|\\appdata\\(?:local|roaming)\z|\\users\\(?:[^\\]+|\*)\z", Plain)] private static partial Regex Writable();
}
