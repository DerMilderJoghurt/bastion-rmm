using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <param name="Key">Bleibt gleich, damit sich gespeicherte Fälle nach Ursache zusammenfassen lassen.</param>
/// <param name="Text">Was passiert ist.</param>
/// <param name="Advice">Was man tun kann.</param>
public sealed record InstallCause(string Key, string Text, string? Advice = null);

/// <summary>
/// Ursache einer fehlgeschlagenen Installation in Worten (ab 0.76.1). Es zählt nur, was die Hersteller zu ihren Fehlernummern schreiben oder was das Protokoll wörtlich nennt:
/// msiexec laut „MsiExec.exe and InstMsi.exe error messages“, winget laut returnCodes.md in microsoft/winget-cli, dazu die festen Meldungen von apt, dpkg, dnf und Co. Sonst bleibt es offen.
/// </summary>
public static partial class InstallCauses
{
    public const string Unknown = "unknown", Failed = "failed";

    public static readonly IReadOnlyDictionary<string, InstallCause> All = new InstallCause[]
    {
        new("busy", "Eine andere Installation läuft gerade.", "Warte, bis sie fertig ist, und versuche es dann noch einmal. Hängt sie, hilft ein Neustart des Geräts."),
        new("reboot", "Vorher muss das Gerät neu gestartet werden.", "Starte das Gerät neu und versuche es dann noch einmal."),
        new("inuse", "Das Programm oder eine seiner Dateien wird gerade benutzt.", "Schließe das Programm am Gerät und versuche es dann noch einmal."),
        new("cancelled", "Die Installation wurde am Gerät abgebrochen.", "Versuche es noch einmal und sag dem Benutzer vorher Bescheid."),
        new("denied", "Es fehlen Rechte.", "Manche Programme lassen sich nur im Konto des Benutzers oder nur mit Administratorrechten installieren. Versuche es mit dem anderen Konto."),
        new("policy", "Eine Richtlinie verbietet die Installation.", "Prüfe die Gruppenrichtlinien für Windows Installer und winget."),
        new("space", "Auf dem Laufwerk ist zu wenig Platz.", "Schaffe Platz, zum Beispiel mit der Datenträgerbereinigung, und versuche es dann noch einmal."),
        new("memory", "Es ist zu wenig Arbeitsspeicher frei.", "Schließe andere Programme oder starte das Gerät neu."),
        new("download", "Das Installationsprogramm ließ sich nicht herunterladen.", "Versuche es später noch einmal. Bleibt es dabei, sperrt vielleicht eine Firewall oder ein Proxy die Adresse des Herstellers."),
        new("network", "Das Gerät erreicht den Server mit dem Paket nicht.", "Prüfe Internet, DNS und Proxy am Gerät."),
        new("hash", "Die heruntergeladene Datei passt nicht zur Prüfsumme der Paketquelle.", "Meist hat der Hersteller gerade eine neue Version veröffentlicht. In ein paar Stunden klappt es in der Regel."),
        new("signature", "Die Sicherheitsprüfung hat das Paket abgelehnt.", "Prüfe die Quelle des Pakets und ihren Signaturschlüssel."),
        new("dependency", "Dem Programm fehlt etwas, das es voraussetzt.", "Das Protokoll nennt, was fehlt. Installiere es zuerst."),
        new("source", "Windows findet das ursprüngliche Installationspaket des Programms nicht mehr.", "Installiere dieselbe Version noch einmal darüber, danach klappt die Deinstallation in der Regel."),
        new("service", "Der Windows Installer antwortet nicht.", "Starte das Gerät neu. Bleibt es dabei, ist der Dienst „Windows Installer“ beschädigt oder abgeschaltet."),
        new("package", "Das Installationspaket ist beschädigt oder passt nicht zu diesem Windows Installer.", "Versuche es noch einmal. Bleibt es dabei, liegt es am Paket des Herstellers."),
        new("other", "Eine andere Version des Programms ist schon installiert.", "Deinstalliere sie zuerst und installiere dann die neue."),
        new("older", "Die ältere Version des Programms lässt sich nicht entfernen.", "Installiere die ältere Version noch einmal darüber oder entferne sie von Hand. Danach klappt es in der Regel."),
        new("step", "Ein Schritt im Installationspaket selbst ist fehlgeschlagen.", "Welcher es war, nennt das Protokoll. Das Paket kommt vom Hersteller, oft hilft ein Neustart oder eine neuere Version."),
        new("newer", "Es ist schon dieselbe oder eine neuere Version installiert."),
        new("system", "Das Programm unterstützt dieses Gerät nicht.", "Prüfe Architektur und Version des Betriebssystems."),
        new("missing", "Das Programm ist nicht mehr installiert oder die Paketquelle kennt es nicht.", "Lade die Liste der Software neu."),
        new("temp", "Der Ordner für temporäre Dateien ist voll oder gesperrt.", "Leere ihn und prüfe seine Rechte."),
        new("noupdate", "Winget findet kein passendes Update für dieses Programm.", "Aktualisiere es auf dem Weg, auf dem es installiert wurde."),
        new("reinstall", "Dieses Programm lässt sich nicht aktualisieren.", "Deinstalliere es und installiere dann die neue Version."),
        new("parameter", "Das Installationsprogramm versteht einen der Parameter nicht.", "Prüfe die weiteren Parameter."),
        new("argument", "Winget lehnt einen der weiteren Parameter oder seinen Wert ab.", "Prüfe Schreibweise und Wert, bei „--architecture“ zum Beispiel x64 oder x86."),
        new("oldwinget", "Winget ist auf diesem Gerät zu alt.", "Aktualisiere am Gerät den „App-Installer“ und versuche es dann noch einmal."),
        new("interrupted", "Eine frühere Installation wurde unterbrochen und blockiert alle weiteren.", "Führe am Gerät „dpkg --configure -a“ aus und versuche es dann noch einmal."),
        new("timeout", "Das Installationsprogramm wurde nicht rechtzeitig fertig.", "Vielleicht wartet es unsichtbar auf eine Eingabe. Per Fernwartung siehst du mehr."),
        new("nouser", "Es ist niemand am Gerät angemeldet.", "Versuche es noch einmal, wenn der Benutzer angemeldet ist."),
        new(Failed, "Das Installationsprogramm ist mit einem schweren Fehler abgebrochen.", "Den genauen Grund nennt nur das Protokoll. Oft hilft schon ein Neustart des Geräts."),
        new(Unknown, "Ursache nicht erkannt.", "Schau ins Protokoll. Den Code kann der Hersteller des Programms erklären."),
    }.ToDictionary(c => c.Key);

    /// <summary>Schlüssel der Ursache, <see cref="Unknown"/> wenn weder Code noch Protokoll sie nennen.</summary>
    public static string Find(string source, int? code, int? inner, string? message, string? log)
    {
        var windows = source is "winget" or "msi" or "windows" or "inno" or "nsis" or "exe";
        // Der Exit-Code des Installationsprogramms sagt mehr als „Installation fehlgeschlagen“ von winget.
        string?[] found =
        [
            inner is { } i ? Windows(i) : null,
            code is { } c && windows ? unchecked((uint)c) >> 16 == 0x8A15 ? Winget(unchecked((uint)c)) : Windows(c) : null,
        ];
        var text = $"{message}\n{log}";
        // Diese Meldungen kommen vom Agent selbst, oft ohne Code.
        if (source == "winget" && Own.FirstOrDefault(o => (message ?? "").Contains(o.Text, StringComparison.Ordinal)).Key is { } own) return own;
        var best = found.FirstOrDefault(f => f is not null and not Failed) ?? (windows ? InMsiLog(text) : InOutput(text)) ?? found.FirstOrDefault(f => f is not null);
        return best ?? (text.Contains("Zeitüberschreitung", StringComparison.Ordinal) ? "timeout" : text.Contains("Es ist niemand am Bildschirm angemeldet", StringComparison.Ordinal) ? "nouser" : Unknown);
    }

    private static readonly (string Text, string Key)[] Own =
    [
        ("Dieses winget ist zu alt", "oldwinget"), ("findet winget dieses Programm nicht", "missing"), ("Winget findet dieses Programm beim angemeldeten Benutzer nicht", "missing"),
        ("Winget findet dieses Programm auf dem Gerät nicht", "missing"), ("Winget findet für dieses Programm kein passendes Update", "noupdate"),
    ];

    /// <summary>Exit-Codes von Windows Installer und Fehlernummern von Windows, auch als HRESULT.</summary>
    private static string? Windows(int code) => unchecked((uint)code) switch
    {
        1618 or 0x80070652 or 0x80240016 => "busy",
        1602 or 1223 or 0x800704C7 or 0x80070642 => "cancelled",
        5 or 740 or 1640 or 1645 or 0x80070005 or 0x800702E4 => "denied",
        32 or 0x80070020 => "inuse",
        1625 or 1643 or 1644 or 1649 or 0x80070659 => "policy",
        112 or 0x80070070 => "space",
        8 or 14 or 0x8007000E => "memory",
        1605 or 1614 or 0x80070645 => "missing",
        1612 or 0x8007064C => "source",
        1601 or 1631 or 1652 => "service",
        1613 or 1619 or 1620 or 1624 or 1635 or 1636 or 1637 or 0x800F081F => "package",
        1632 => "temp",
        1633 or 1654 or 1259 or 1623 or 0x80240017 => "system",
        1638 or 0x80070666 => "other",
        1639 or 87 => "parameter",
        1603 or 0x80070643 => Failed,
        0x80240034 => "download",
        0x8024402C or 0x80072EE7 or 0x80072EE2 or 0x80072EFD or 0x80072EFE or 0x8024401C or 0x80244022 => "network",
        _ => null,
    };

    private static string? Winget(uint code) => code switch
    {
        0x8A150102 or 0x8A15006D => "busy",
        0x8A15010A => "reboot",
        0x8A150101 or 0x8A150103 or 0x8A150111 => "inuse",
        0x8A15010C => "cancelled",
        0x8A150019 or 0x8A150056 or 0x8A15007D => "denied",
        0x8A15003A or 0x8A15010F => "policy",
        0x8A150105 => "space",
        0x8A150106 => "memory",
        0x8A150008 or 0x8A15002E or 0x8A15006B => "download",
        0x8A150107 => "network",
        0x8A150011 => "hash",
        0x8A15002D or 0x8A150060 => "signature",
        0x8A150104 or 0x8A150110 => "dependency",
        0x8A150061 or 0x8A15010D => "other",
        0x8A15004F or 0x8A15010E => "newer",
        0x8A150010 or 0x8A150113 => "system",
        0x8A150014 or 0x8A15002F => "missing",
        0x8A15002B or 0x8A150050 or 0x8A150068 => "noupdate",
        0x8A150114 => "reinstall",
        0x8A150112 or 0x8A150059 => "parameter",
        0x8A150002 => "argument",
        0x8A150006 or 0x8A150108 or 0x8A150115 => Failed,
        _ => null,
    };

    /// <summary>Nummern der Meldungen in einem MSI-Protokoll, siehe „Windows Installer Error Messages“.</summary>
    private static string? InMsiLog(string text)
    {
        if (text.Contains("Out of disk space", StringComparison.OrdinalIgnoreCase)) return "space";
        return MsiError().Match(text) is not { Success: true } m ? null : m.Groups[1].Value switch
        {
            "1500" => "busy",
            "1306" => "inuse",
            "1307" => "space",
            "1303" or "1730" or "1925" => "denied",
            "1706" => "source",
            "1714" => "older",
            "1720" or "1721" or "1722" => "step",
            _ => null,
        };
    }

    private static string? InOutput(string text)
    {
        foreach (var (pattern, key) in Outputs) if (text.Contains(pattern, StringComparison.OrdinalIgnoreCase)) return key;
        return null;
    }

    // Bastion startet diese Programme mit LC_ALL=C, die Meldungen sind deshalb immer englisch.
    private static readonly (string Pattern, string Key)[] Outputs =
    [
        ("dpkg was interrupted", "interrupted"),
        ("läuft seit über", "busy"), ("Could not get lock", "busy"), ("Unable to acquire the dpkg frontend lock", "busy"), ("Waiting for process with pid", "busy"), ("another process is already running", "busy"), ("System management is locked", "busy"),
        ("No space left on device", "space"), ("You don't have enough free space", "space"), ("not enough free disk space", "space"),
        ("Temporary failure resolving", "network"), ("Could not resolve", "network"), ("Could not connect to", "network"), ("Network is unreachable", "network"),
        ("NO_PUBKEY", "signature"), ("is not signed", "signature"), ("GPG check FAILED", "signature"), ("The following signatures", "signature"),
        ("unmet dependencies", "dependency"), ("Depsolve Error", "dependency"), ("nothing provides", "dependency"),
        ("Unable to locate package", "missing"), ("No match for argument", "missing"), ("No available formula or cask", "missing"),
        ("has running apps", "inuse"), ("404  Not Found", "download"), ("Failed to fetch", "download"), ("Permission denied", "denied"),
    ];

    /// <summary>Zeile aus dem Protokoll, die den Fehler nennt, wörtlich. null, wenn es keine gibt.</summary>
    public static string? Detail(string source, string? log)
    {
        if (string.IsNullOrEmpty(log)) return null;
        if (MsiLine().Match(log) is { Success: true } m) return Clip(m.Value);
        var lines = log.Split('\n').Select(l => l.Trim());
        // „E: “ schreiben apt und dpkg, „Error: “ dnf, Homebrew und Snap.
        return lines.LastOrDefault(l => ErrorLine().IsMatch(l)) is { } line ? Clip(line) : null;
    }

    /// <summary>Exit-Code des Installationsprogramms aus der Ausgabe von winget, z. B. „Installation fehlgeschlagen mit Exitcode: 1603“.</summary>
    public static int? InnerCode(string? output)
        => output is not null && ExitCode().Matches(output).LastOrDefault() is { } m && long.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= int.MinValue and <= uint.MaxValue ? unchecked((int)n) : null;

    /// <summary>1603, aber 0x8A150102.</summary>
    public static string Show(int code) => code is < 0 or > 0xFFFFF ? "0x" + unchecked((uint)code).ToString("X8", System.Globalization.CultureInfo.InvariantCulture) : code.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Clip(string line) => line.Trim() is { Length: > 300 } long_ ? long_[..300] + " …" : line.Trim();

    [GeneratedRegex(@"\b(?:Error|Fehler) (1[3-9]\d\d)\s?[.:]", RegexOptions.CultureInvariant)] private static partial Regex MsiError();
    [GeneratedRegex(@"\b(?:Error|Fehler) 1[3-9]\d\d\s?[.:][^\n]*", RegexOptions.CultureInvariant)] private static partial Regex MsiLine();
    [GeneratedRegex(@"^(?:E: |dpkg: error|Error: |error: |curl: \(|pacman: |snap: )", RegexOptions.CultureInvariant)] private static partial Regex ErrorLine();
    [GeneratedRegex(@"^(?!\[ende\]).*?(?:exit\s?code|code de sortie|código de salida|código de saída|codice di uscita)\s*:\s*'?(-?\d{1,10})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)] private static partial Regex ExitCode();
}
