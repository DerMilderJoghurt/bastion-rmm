using System.Net;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Library;

/// <summary>Hinweis zu einer Zeile.</summary>
/// <param name="Line">Ab 1, 0 = zum ganzen Skript.</param>
/// <param name="More">Einzelheit, zum Beispiel die Adresse.</param>
public sealed record ReviewHint(int Line, string Text, string More = "");

/// <summary>Zeile eines Vergleichs.</summary>
/// <param name="Kind">same, add oder del.</param>
public sealed record DiffLine(string Kind, int Old, int New, string Text);

/// <summary>Hilfen zum Lesen: worauf beim Prüfen zu achten ist, was sich geändert hat und was beim Teilen niemand sehen soll.</summary>
public static partial class ScriptReview
{
    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly (Regex Pattern, string Text)[] Watch =
    [
        (new(@"\b(?:Invoke-Expression|iex)\b|\beval\s|\|\s*(?:ba)?sh\b|\[scriptblock\]::Create", Any), "führt Text als Befehl aus"),
        (new(@"FromBase64String|-(?:enc|encodedcommand)\b|base64\s+(?:-d|--decode)", Any), "entschlüsselt versteckten Text"),
        (new(@"Invoke-WebRequest|Invoke-RestMethod|\b(?:iwr|irm|curl|wget)\b|DownloadString|DownloadFile|Net\.WebClient|HttpClient|Start-BitsTransfer|bitsadmin", Any), "lädt etwas aus dem Internet oder schickt etwas dorthin"),
        (new(@"Remove-Item\b.*-Recurse|\brm\s+(?:-\w*r\w*|--recursive)|\brmdir\s+/s|\brd\s+/s|\bdel\s+/s", Any), "löscht Dateien samt Unterordnern"),
        (new(@"\bFormat-Volume|Clear-Disk|\bmkfs|\bdd\s+if=|\bformat\s+[a-z]:|Remove-Partition|diskpart", Any), "löscht ganze Laufwerke"),
        (new(@"Set-MpPreference|Add-MpPreference|DisableRealtimeMonitoring|netsh\s+advfirewall\s+set|Set-NetFirewallProfile|\bufw\s+disable|setenforce\s+0", Any), "ändert den Schutz des Geräts"),
        (new(@"New-LocalUser|Add-LocalGroupMember|net\s+(?:user|localgroup)\s+.*\/add|\buseradd\b|usermod\s+.*-aG|Set-LocalUser|\bchpasswd\b", Any), "ändert Benutzer oder Gruppen"),
        (new(@"Register-ScheduledTask|schtasks\b.*\/create|\bcrontab\b|CurrentVersion\\Run|New-Service|sc(?:\.exe)?\s+create|systemctl\s+enable", Any), "richtet etwas ein, das von selbst startet"),
        (new(@"Restart-Computer|Stop-Computer|\bshutdown\b|\breboot\b|\bpoweroff\b", Any), "startet das Gerät neu oder schaltet es aus"),
        (new(@"Get-Credential|Export-Clixml|ConvertFrom-SecureString|mimikatz|\bsekurlsa\b|\/etc\/shadow|\bSAM\b.*save|lsass", Any), "greift auf Kennwörter zu"),
        (new(@"Set-ItemProperty|New-ItemProperty|Remove-ItemProperty|\breg(?:\.exe)?\s+(?:add|delete)", Any), "ändert die Registrierung"),
        (new(@"Uninstall-|msiexec\b.*\/x|apt(?:-get)?\s+(?:remove|purge)|winget\s+uninstall", Any), "entfernt Programme"),
    ];

    [GeneratedRegex(@"https?://([^\s/""'`)<>]+)", RegexOptions.IgnoreCase)] private static partial Regex Address();
    [GeneratedRegex(@"[A-Za-z0-9+/]{120,}={0,2}")] private static partial Regex Blob();

    /// <summary>„Darauf achten“. Nur eine Lesehilfe.</summary>
    public static List<ReviewHint> Hints(string script)
    {
        List<ReviewHint> list = [];
        var lines = script.Split('\n');
        for (var i = 0; i < lines.Length && list.Count < 60; i++)
        {
            var line = lines[i];
            if (Comment(line)) continue;
            foreach (var (pattern, text) in Watch)
                if (pattern.IsMatch(line)) list.Add(new(i + 1, text, Address().Match(line) is { Success: true } a ? a.Groups[1].Value : ""));
            if (Blob().IsMatch(line)) list.Add(new(i + 1, "enthält einen langen unlesbaren Text"));
            if (line.Length > 1000) list.Add(new(i + 1, "ist auffällig lang, lies auch das Ende"));
        }
        return list;
    }

    private static bool Comment(string line) => line.TrimStart() is var t && (t.StartsWith('#') || t.StartsWith("::", StringComparison.Ordinal) || t.StartsWith("rem ", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(?<![\d.])(\d{1,3}(?:\.\d{1,3}){3})(?![\d.])")] private static partial Regex Ip();
    [GeneratedRegex(@"\\\\[\w.-]+\\[\w$.-]+")] private static partial Regex Share();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")] private static partial Regex Mail();
    [GeneratedRegex(@"(?:kennwort|passwor[dt]|pwd|secret|token|api_?key)\w*[""']?\s*[:=]\s*(?:""(?!\$)[^""]{3,}""|'[^']{3,}')", RegexOptions.IgnoreCase)] private static partial Regex Password();
    [GeneratedRegex(@"\b(?:gh[pousr]_\w{30,}|github_pat_\w{40,}|AKIA[0-9A-Z]{16}|xox[abp]-[\w-]{20,}|eyJ[\w-]{20,}\.[\w-]{20,}|sk-[\w-]{20,})\b|-----BEGIN [A-Z ]*PRIVATE KEY")] private static partial Regex Key();
    [GeneratedRegex(@"\b[\w-]+(?:\.[\w-]+)*\.(?:local|lan|intern|internal|home|corp)\b", RegexOptions.IgnoreCase)] private static partial Regex InnerHost();

    /// <summary>Was vor dem Teilen herausmuss: interne Adressen, Namen aus Bastion und alles, was nach Kennwort aussieht.</summary>
    /// <param name="names">Namen von Kunden, Standorten, Geräten und Benutzern.</param>
    public static List<ReviewHint> Private(string text, IReadOnlyCollection<string> names)
    {
        List<ReviewHint> list = [];
        var known = names.Where(n => n.Trim().Length >= 4).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length && list.Count < 100; i++)
        {
            var line = lines[i];
            foreach (Match m in Ip().Matches(line)) if (IPAddress.TryParse(m.Value, out var ip) && Inner(ip)) list.Add(new(i + 1, "enthält eine interne Adresse", m.Value));
            foreach (Match m in Share().Matches(line)) list.Add(new(i + 1, "enthält eine Freigabe", m.Value));
            foreach (Match m in InnerHost().Matches(line)) list.Add(new(i + 1, "enthält einen internen Namen", m.Value));
            foreach (Match m in Mail().Matches(line)) list.Add(new(i + 1, "enthält eine E-Mail-Adresse", m.Value));
            if (Password().IsMatch(line) || Key().IsMatch(line)) list.Add(new(i + 1, "sieht nach Kennwort oder Schlüssel aus"));
            foreach (var name in known)
                if (line.IndexOf(name, StringComparison.OrdinalIgnoreCase) is >= 0 and var at && (at == 0 || !char.IsLetterOrDigit(line[at - 1])) && (at + name.Length == line.Length || !char.IsLetterOrDigit(line[at + name.Length])))
                    list.Add(new(i + 1, "enthält einen Namen aus deinem Bastion", name));
        }
        return list;
    }

    private static bool Inner(IPAddress ip) => ip.GetAddressBytes() is [var a, var b, ..] && (a == 10 || a == 192 && b == 168 || a == 172 && b is >= 16 and < 32 || a == 100 && b is >= 64 and < 128 || a == 169 && b == 254);

    /// <summary>Zeilenweiser Vergleich. Ist er zu groß, gilt alles als ersetzt.</summary>
    public static List<DiffLine> Diff(string from, string to)
    {
        var (a, b) = (from.Split('\n'), to.Split('\n'));
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        var end = 0;
        while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        List<DiffLine> list = [.. Enumerable.Range(0, start).Select(i => new DiffLine("same", i + 1, i + 1, a[i]))];
        var (n, m) = (a.Length - start - end, b.Length - start - end);
        if ((long)n * m <= 9_000_000)
        {
            var best = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
                for (var j = m - 1; j >= 0; j--) best[i, j] = a[start + i] == b[start + j] ? best[i + 1, j + 1] + 1 : Math.Max(best[i + 1, j], best[i, j + 1]);
            var (x, y) = (0, 0);
            while (x < n || y < m)
            {
                if (x < n && y < m && a[start + x] == b[start + y]) { list.Add(new("same", start + x + 1, start + y + 1, a[start + x])); x++; y++; }
                else if (x < n && (y == m || best[x + 1, y] >= best[x, y + 1])) { list.Add(new("del", start + x + 1, 0, a[start + x])); x++; }
                else { list.Add(new("add", 0, start + y + 1, b[start + y])); y++; }
            }
        }
        else
        {
            list.AddRange(Enumerable.Range(0, n).Select(i => new DiffLine("del", start + i + 1, 0, a[start + i])));
            list.AddRange(Enumerable.Range(0, m).Select(i => new DiffLine("add", 0, start + i + 1, b[start + i])));
        }
        list.AddRange(Enumerable.Range(0, end).Select(i => new DiffLine("same", a.Length - end + i + 1, b.Length - end + i + 1, a[a.Length - end + i])));
        return list;
    }
}
