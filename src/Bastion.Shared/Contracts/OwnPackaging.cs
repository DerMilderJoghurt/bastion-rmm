using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Eigene Pakete (ab 0.101.0): Installationsprogramme, die in Bastion hochgeladen sind.</summary>
public static class OwnPackaging
{
    /// <summary>Steht in Kennungen vor dem Paket, zum Beispiel „own:beispiel-warenwirtschaft“.</summary>
    public const string Manager = "own";
    /// <summary>Angaben im Auftrag: der <see cref="OwnPackageOrder"/> als JSON und die Unterschrift des Servers.</summary>
    public const string OrderArg = "package", SignatureArg = "signature";
    /// <summary>Setzt der Agent erst am Gerät ein, der Ordner steht vorher nicht fest.</summary>
    public const string Folder = "{{Paketordner}}";
    /// <summary>Datei zu einem Auftrag (<c>{0}</c> = Auftrag, <c>{1}</c> = Prüfsumme).</summary>
    public const string DownloadPathFormat = "/api/agent/packages/{0:N}/{1}";
    public const int MaxFiles = 21;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
}

/// <summary>Eine Datei des Pakets.</summary>
/// <param name="Url">Link direkt zum Speicher, nur kurz gültig. Ohne ihn oder wenn er nicht klappt, kommt die Datei von Bastion.</param>
public sealed record OwnPackageFile(string Name, string Sha256, long Size, string? Url = null);

/// <summary>Woran sich das Programm in der Software-Liste erkennen lässt, egal wer es installiert hat.</summary>
/// <param name="Codes">Kennungen von Windows Installer aus allen Versionen des Pakets.</param>
/// <param name="InstalledAs">Vom Admin vorgegebener Name, Sterne stehen für beliebigen Text. Dann zählen <paramref name="Names"/> nicht.</param>
/// <param name="Names">Name des Pakets und der Name, den Bastion bei einer früheren Installation gesehen hat.</param>
public sealed record OwnPackageMatch(IReadOnlyList<string> Codes, string? InstalledAs, IReadOnlyList<string> Names);

/// <summary>Bedeutung eines Exit-Codes, die der Hersteller anders vergibt als Windows Installer.</summary>
/// <param name="Means">ok, reboot oder failed.</param>
public sealed record OwnExitCode(int Code, string Means, string? Text = null)
{
    public const string Fine = "ok", Reboot = "reboot", Failed = "failed";
}

/// <summary>Auftrag für genau ein Gerät. Der Server unterschreibt den ganzen Text, der Agent nimmt nichts anderes an.</summary>
/// <param name="Job">Auftrag in der History, damit lädt das Gerät die Dateien.</param>
/// <param name="Action">install, upgrade oder uninstall, siehe <see cref="InstallActions"/>.</param>
/// <param name="Kind">msi, inno, nsis, installshield, burn, squirrel, msiexe oder exe.</param>
/// <param name="Files">Die erste Datei ist das Installationsprogramm. Bei einer Deinstallation leer, wenn sie ohne auskommt.</param>
/// <param name="Arguments">Fertige Parameter, nur <see cref="OwnPackaging.Folder"/> füllt der Agent. null = bei einer Deinstallation den Weg nehmen, den das Programm selbst nennt.</param>
/// <param name="Secrets">Werte aus Feldern vom Typ Passwort. Sie dürfen in keiner Ausgabe und keinem Protokoll stehen.</param>
/// <param name="Version">Version des Pakets.</param>
/// <param name="Shown">So nennt sich diese Version in der Software-Liste, wenn das bekannt ist.</param>
/// <param name="ProductCode">Kennung von Windows Installer aus der Datei.</param>
/// <param name="Unlisted">Das Paket hinterlässt keinen Eintrag in der Software-Liste, zum Beispiel Vorlagen oder Schriften.</param>
/// <param name="Until">Danach nimmt der Agent den Auftrag nicht mehr an.</param>
public sealed record OwnPackageOrder(Guid Job, Guid Agent, string Package, string Name, string Version, string Action, string Kind, IReadOnlyList<OwnPackageFile> Files, string? Arguments, IReadOnlyList<string> Secrets,
    int TimeoutMinutes, IReadOnlyList<OwnExitCode> Codes, OwnPackageMatch Match, string? Shown, string? ProductCode, bool Unlisted, DateTimeOffset Until);

/// <summary>Findet ein Programm in der Software-Liste. Server und Agent müssen dabei zum selben Ergebnis kommen.</summary>
public static partial class ProgramMatch
{
    public static SoftwareDto? Find(IEnumerable<SoftwareDto> software, OwnPackageMatch match)
    {
        var list = software as IReadOnlyCollection<SoftwareDto> ?? [.. software];
        return Best(list.Where(s => match.Codes.Any(c => s.Id.EndsWith("|" + c, StringComparison.OrdinalIgnoreCase))))
            ?? Best(list.Where(s => match.InstalledAs is { Length: > 0 } pattern ? Matches(pattern, s.Name) : match.Names.Any(n => Same(n, s.Name))));
    }

    /// <summary>Für alle installierte Programme gehen vor, sonst das mit der höheren Version.</summary>
    private static SoftwareDto? Best(IEnumerable<SoftwareDto> found) => found.OrderByDescending(s => s.Scope != "user").ThenByDescending(s => VersionOf(s) ?? "", Comparer<string>.Create(ProgramVersion.Compare)).FirstOrDefault();

    /// <summary>Manche Programme nennen ihre Version nur im Namen.</summary>
    public static string? VersionOf(SoftwareDto s) => !string.IsNullOrWhiteSpace(s.Version) ? s.Version.Trim() : InName().Match(s.Name) is { Success: true } m ? m.Value : null;

    /// <summary>„LibreOffice *“, Sterne stehen für beliebigen Text.</summary>
    public static bool Matches(string pattern, string name)
        => pattern.Contains('*') ? Regex.IsMatch(name, "^" + string.Join(".*", pattern.Split('*').Select(Regex.Escape)) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) : name.Equals(pattern, StringComparison.OrdinalIgnoreCase);

    /// <summary>„7-Zip 26.00 (x64)“ ist „7-Zip“, „Firefox Focus“ aber nicht „Firefox“.</summary>
    public static bool Same(string package, string program)
        => package.Length > 0 && program.StartsWith(package, StringComparison.OrdinalIgnoreCase) && (program.Length == package.Length || Rest().IsMatch(program[package.Length..]));

    /// <summary>„Beispiel 12.4.1 (x64)“ ohne das, was sich mit der nächsten Version ändert.</summary>
    public static string Bare(string program) => Tail().Replace(program, "").Trim() is { Length: > 1 } bare ? bare : program.Trim();

    [GeneratedRegex(@"\d+(?:\.\d+)+")] private static partial Regex InName();
    [GeneratedRegex(@"^\s+(?:-\s+)?(?:\(|v?\d|version\s|(?:x64|x86|amd64|arm64|win64|win32)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Rest();
    [GeneratedRegex(@"\s+(?:-\s+)?(?:version\s+)?v?\d+(?:\.\d+)+\b.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Tail();
}

/// <summary>Versionen von Programmen vergleichen. Sie folgen keinem gemeinsamen Muster, deshalb zählt jede Zahl für sich.</summary>
public static partial class ProgramVersion
{
    /// <summary>Vergleicht zahlenweise. Ein Zusatz wie „~rc1“ zählt weniger als keiner, so wie bei Debian.</summary>
    public static int Compare(string a, string b)
    {
        // Die Epoche vor dem Doppelpunkt geht bei APT und DNF allem anderen vor. Der Agent nennt sie nicht immer, dann bleibt sie außen vor.
        var (left, right) = (Epoch(a), Epoch(b));
        if (left.Epoch is { } x && right.Epoch is { } y && x != y) return x.CompareTo(y);
        var (l, r) = (Parts().Matches(left.Tail), Parts().Matches(right.Tail));
        for (var i = 0; i < Math.Max(l.Count, r.Count); i++)
        {
            var (p, q) = (i < l.Count ? l[i].Value : "", i < r.Count ? r[i].Value : "");
            if (p == q) continue;
            if (p.StartsWith('~') || q.StartsWith('~')) return p.StartsWith('~') && !q.StartsWith('~') ? -1 : q.StartsWith('~') && !p.StartsWith('~') ? 1 : string.CompareOrdinal(p, q);
            var (numberP, numberQ) = (p.Length == 0 || char.IsAsciiDigit(p[0]), q.Length == 0 || char.IsAsciiDigit(q[0]));
            var c = numberP && numberQ ? Number(p, q) : numberP != numberQ ? numberP ? p.Length == 0 ? -1 : 1 : q.Length == 0 ? 1 : -1 : string.CompareOrdinal(p, q);
            if (c != 0) return c;
        }
        return 0;
    }
    /// <summary>„26.00“ und „26.0“ sind dieselbe Version.</summary>
    public static bool Same(string? a, string? b) => a == b || a is not null && b is not null && Compare(a, b) == 0;
    private static (long? Epoch, string Tail) Epoch(string v) => v.IndexOf(':') is > 0 and var i && long.TryParse(v[..i], out var n) ? (n, v[(i + 1)..]) : (null, v);
    private static int Number(string a, string b)
    {
        (a, b) = (a.TrimStart('0'), b.TrimStart('0'));
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
    }
    [GeneratedRegex(@"\d+|~?[A-Za-z]+")] private static partial Regex Parts();
}
