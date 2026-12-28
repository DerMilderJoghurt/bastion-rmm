using System.Globalization;

namespace Bastion.Shared.Contracts;

/// <param name="Value">So, wie Windows ihn speichert.</param>
public sealed record DefenderChoice(string Value, string Label);

/// <summary>Eine Einstellung von Microsoft Defender Antivirus (ab 0.100.0).</summary>
/// <param name="Name">Name bei Set-MpPreference und MSFT_MpPreference.</param>
/// <param name="Type">switch, choice, number, time, text oder list (je Zeile ein Eintrag).</param>
/// <param name="Invert">Windows speichert „Ausschalten“, Bastion zeigt „An“.</param>
/// <param name="Default">Wert ab Werk. Gibt Windows keinen heraus, gilt dieser.</param>
/// <param name="Strength">Werte von schwach nach stark, null = hat mit der Stärke des Schutzes nichts zu tun.</param>
/// <param name="Tamper">Der Manipulationsschutz hält diesen Wert fest.</param>
/// <param name="Policy">Ort der Gruppenrichtlinie unter SOFTWARE\Policies\Microsoft\Windows Defender.</param>
/// <param name="Intune">Name unter „Policy Manager“.</param>
/// <param name="Server">Gibt es nur auf Windows Server.</param>
/// <param name="More">Steht erst nach „Alle anzeigen“ da.</param>
public sealed record DefenderSetting(string Key, string Name, string Group, string Title, string Hint, string Type, string Default, IReadOnlyList<DefenderChoice>? Choices = null, bool Invert = false, IReadOnlyList<string>? Strength = null,
    bool Tamper = false, string? Policy = null, string? Intune = null, int Min = 0, int Max = 0, string? Unit = null, bool Server = false, bool More = false)
{
    /// <summary>Der Wert in Worten, für Anzeige und Activity Feed.</summary>
    public string Say(string? value) => value is null ? "nicht vorgegeben" : Type switch
    {
        "switch" => value == "1" ? "An" : "Aus",
        "choice" => Choices!.FirstOrDefault(c => c.Value == value)?.Label ?? $"Anderer Wert ({value})",
        "number" => Unit is null ? value : $"{value} {Unit}",
        "list" => value.Length == 0 ? "Keine" : string.Join(", ", value.Split('\n')),
        _ => value.Length == 0 ? "Nichts eingetragen" : value,
    };
}

/// <param name="Text">Erklärung unter der Überschrift.</param>
public sealed record DefenderGroup(string Key, string Title, string Text);

/// <summary>
/// Alle Einstellungen, die Bastion bei Defender kennt, für Server, Agent und Oberfläche gleich.
/// Namen und Werte: https://learn.microsoft.com/powershell/module/defender/set-mppreference,
/// Manipulationsschutz: https://learn.microsoft.com/defender-endpoint/prevent-changes-to-security-settings-with-tamper-protection
/// </summary>
public static class DefenderSettings
{
    public const string Realtime = "realtime", AsrPrefix = "asr.";
    public const int MaxLines = 100, MaxText = 1000;

    public static readonly IReadOnlyList<DefenderGroup> Groups =
    [
        new("protect", "Schutz", "Was Defender ständig überwacht."),
        new("schedule", "Geplante Prüfung", "In der Ortszeit des Geräts."),
        new("scope", "Was geprüft wird", "Gilt für jede Prüfung, auch für die geplante."),
        new("definitions", "Definitionen", "Die Liste bekannter Schadsoftware."),
        new("actions", "Bei einem Fund", "Was Defender ohne Rückfrage macht."),
        new("ransom", "Schutz vor Erpressungssoftware", "Überwachter Ordnerzugriff: Nur bekannte Programme dürfen in geschützte Ordner schreiben."),
        new("asr", "Regeln für die Angriffsfläche", "Regeln von Microsoft gegen typische Angriffswege."),
        new("more", "Weitere", "Selten gebraucht."),
    ];

    private static readonly DefenderChoice[] Block = [new("0", "Aus"), new("2", "Nur protokollieren"), new("1", "Blockieren")],
        AsrModes = [new("0", "Aus"), new("2", "Nur protokollieren"), new("6", "Warnen"), new("1", "Blockieren")],
        Action = [new("0", "Empfohlen"), new("2", "Quarantäne"), new("3", "Entfernen")],
        Days = [new("8", "Nie"), new("0", "Jeden Tag"), new("2", "Montag"), new("3", "Dienstag"), new("4", "Mittwoch"), new("5", "Donnerstag"), new("6", "Freitag"), new("7", "Samstag"), new("1", "Sonntag")],
        Rings = [new("0", "Vorgabe von Windows"), new("2", "Beta"), new("3", "Vorschau"), new("4", "Früh"), new("5", "Spät")],
        Guards = [new("0", "Vorgabe von Windows"), new("4", "Aus"), new("2", "Nur protokollieren"), new("1", "Blockieren")];
    private static readonly string[] OnOff = ["0", "1"], Stricter = ["0", "2", "1"];

    private static DefenderSetting Switch(string key, string name, string group, string title, string hint, bool on, bool invert = false, bool guards = false, bool tamper = false, string? policy = null, string? intune = null, bool server = false, bool more = false)
        => new(key, name, group, title, hint, "switch", on ? "1" : "0", null, invert, guards ? OnOff : null, tamper, policy, intune, Server: server, More: more);
    private static DefenderSetting Choice(string key, string name, string group, string title, string hint, string normal, DefenderChoice[] choices, string[]? strength = null, bool tamper = false, string? policy = null, string? intune = null, bool more = false)
        => new(key, name, group, title, hint, "choice", normal, choices, false, strength, tamper, policy, intune, More: more);
    private static DefenderSetting Number(string key, string name, string group, string title, string hint, int normal, int min, int max, string unit, string? policy = null, string? intune = null, bool more = false)
        => new(key, name, group, title, hint, "number", normal.ToString(CultureInfo.InvariantCulture), null, false, null, false, policy, intune, min, max, unit, More: more);
    private static DefenderSetting Free(string key, string name, string group, string title, string hint, string type, string? policy = null, string? intune = null, bool more = false)
        => new(key, name, group, title, hint, type, type == "time" ? "02:00" : "", null, false, null, false, policy, intune, More: more);

    /// <summary>Alle Regeln aus „Attack surface reduction rules reference“ von Microsoft, Stand Dezember 2026. Basic: von Microsoft immer empfohlen.</summary>
    public static readonly IReadOnlyList<(string Id, string Title, bool Basic)> Asr =
    [
        ("56a863a9-875e-4185-98a7-b882c64b5ce5", "Angreifbare signierte Treiber", true),
        ("9e6c4e1f-7d60-472f-ba1a-a39ef669e4b2", "Diebstahl von Anmeldedaten aus Windows (LSASS)", true),
        ("e6db77e5-3df2-4cf1-b95a-636979351e5b", "Dauerhaftes Einnisten über WMI", true),
        ("7674ba52-37eb-4a4f-a9a1-f0f9a1619a2c", "Adobe Reader startet andere Programme", false),
        ("d4f940ab-401b-4efc-aadc-ad5f3c50688a", "Office startet andere Programme", false),
        ("be9ba2d9-53ea-4cdc-84e5-9b1eeee46550", "Ausführbare Dateien aus E-Mails", false),
        ("01443614-cd74-433a-b99e-2ecdc07bfc25", "Unbekannte und seltene Programme", false),
        ("5beb7efe-fd9a-4556-801d-275e5ffc04cc", "Verschleierte Skripte", false),
        ("d3e037e1-3eb8-44c8-a917-57927947596d", "JavaScript und VBScript starten Heruntergeladenes", false),
        ("3b576869-a4ec-4529-8536-b80a7769e899", "Office legt ausführbare Dateien an", false),
        ("75668c1f-73b5-4cf0-bb93-3ecf5cb7cc84", "Office greift in andere Programme ein", false),
        ("26190899-1602-49e8-8b27-eb1d0a1ce869", "Outlook startet andere Programme", false),
        ("d1e49aac-8f56-4280-b9ba-993a6d77406c", "Programmstarts über PsExec und WMI", false),
        ("33ddedf1-c6e0-47cb-833e-de6133960387", "Neustart in den abgesicherten Modus", false),
        ("b2b3f03d-6a65-4f7b-a9c7-1c7ef74a9ba4", "Unsignierte Programme von USB-Sticks", false),
        ("c0033c00-d16d-4114-a5a0-dc9b3a7d2ceb", "Kopierte oder nachgemachte Systemprogramme", false),
        ("a8f5898e-1dc8-49a9-9878-85004b8a61e6", "Webshells auf Servern", false),
        ("92e97fa1-2edf-4476-bdd6-9dd0b4dddc7b", "Office-Makros rufen Windows-Funktionen auf", false),
        ("c1db55ab-c21a-4637-bb3f-a12568109d35", "Zusätzlicher Schutz vor Erpressungssoftware", false),
    ];

    public static readonly IReadOnlyList<DefenderSetting> All =
    [
        Switch(Realtime, "DisableRealtimeMonitoring", "protect", "Echtzeitschutz", "Prüft Dateien beim Öffnen und Speichern", true, true, true, true, @"Real-Time Protection\DisableRealtimeMonitoring", "AllowRealtimeMonitoring"),
        Switch("behavior", "DisableBehaviorMonitoring", "protect", "Verhaltensüberwachung", "Erkennt verdächtiges Verhalten laufender Programme", true, true, true, true, @"Real-Time Protection\DisableBehaviorMonitoring", "AllowBehaviorMonitoring"),
        Switch("downloads", "DisableIOAVProtection", "protect", "Downloads und Anhänge prüfen", "Gleich beim Speichern aus Browser und E-Mail", true, true, true, true, @"Real-Time Protection\DisableIOAVProtection", "AllowIOAVProtection"),
        Switch("scripts", "DisableScriptScanning", "protect", "Skripte prüfen", "PowerShell, JavaScript und VBScript", true, true, true, false, @"Real-Time Protection\DisableScriptScanning", "AllowScriptScanning"),
        Choice("cloud", "MAPSReporting", "protect", "Cloudschutz", "Fragt bei unbekannten Dateien bei Microsoft nach", "2", [new("0", "Aus"), new("1", "Einfach"), new("2", "Erweitert")], ["0", "1", "2"], true, @"Spynet\SpynetReporting", "AllowCloudProtection"),
        Choice("cloudlevel", "CloudBlockLevel", "protect", "Cloud-Sperrstufe", "Wie streng Unbekanntes gesperrt wird", "0", [new("0", "Standard"), new("1", "Mittel"), new("2", "Hoch"), new("4", "Sehr hoch"), new("6", "Nur Bekanntes zulassen")], ["0", "1", "2", "4", "6"], policy: @"MpEngine\MpCloudBlockLevel", intune: "CloudBlockLevel"),
        Choice("samples", "SubmitSamplesConsent", "protect", "Dateien an Microsoft senden", "Zum Untersuchen verdächtiger Dateien", "1", [new("0", "Immer fragen"), new("1", "Nur ungefährliche"), new("2", "Nie"), new("3", "Alle")], policy: @"Spynet\SubmitSamplesConsent", intune: "SubmitSamplesConsent"),
        Choice("pua", "PUAProtection", "protect", "Unerwünschte Programme", "Werbeleisten, Bündel-Installer und Ähnliches", "0", Block, Stricter, policy: "PUAProtection", intune: "PUAProtection"),
        Choice("network", "EnableNetworkProtection", "protect", "Netzwerkschutz", "Sperrt Verbindungen zu bekannten schädlichen Adressen", "0", Block, Stricter, policy: @"Windows Defender Exploit Guard\Network Protection\EnableNetworkProtection", intune: "EnableNetworkProtection"),
        Switch("networkserver", "AllowNetworkProtectionOnWinServer", "protect", "Netzwerkschutz auf Servern erlauben", "Ohne das wirkt der Netzwerkschutz auf Windows Server nicht", false, policy: @"Windows Defender Exploit Guard\Network Protection\AllowNetworkProtectionOnWinServer", server: true),

        Choice("scankind", "ScanParameters", "schedule", "Art", "", "1", [new("1", "Schnellprüfung"), new("2", "Vollständige Prüfung")], policy: @"Scan\ScanParameters", intune: "ScanParameter"),
        Choice("scanday", "ScanScheduleDay", "schedule", "Tag", "", "8", Days, policy: @"Scan\ScheduleDay", intune: "ScheduleScanDay"),
        Free("scantime", "ScanScheduleTime", "schedule", "Uhrzeit", "", "time", @"Scan\ScheduleTime", "ScheduleScanTime"),
        Number("scancpu", "ScanAvgCPULoadFactor", "schedule", "Prozessor höchstens", "Im Schnitt während einer Prüfung, 0 bremst nicht", 50, 0, 100, "%", @"Scan\AvgCPULoadFactor", "AvgCPULoadFactor"),
        Switch("scanidle", "ScanOnlyIfIdleEnabled", "schedule", "Nur wenn niemand am Gerät arbeitet", "", true, policy: @"Scan\ScanOnlyIfIdle"),
        Switch("scancatch", "DisableCatchupQuickScan", "schedule", "Verpasste Schnellprüfung nachholen", "", false, true, policy: @"Scan\DisableCatchupQuickScan", intune: "DisableCatchupQuickScan"),
        Switch("scancatchfull", "DisableCatchupFullScan", "schedule", "Verpasste vollständige Prüfung nachholen", "", false, true, policy: @"Scan\DisableCatchupFullScan", intune: "DisableCatchupFullScan"),
        Switch("scanfresh", "CheckForSignaturesBeforeRunningScan", "schedule", "Vorher Definitionen aktualisieren", "", false, policy: @"Scan\CheckForSignaturesBeforeRunningScan", intune: "CheckForSignaturesBeforeRunningScan"),

        Switch("archives", "DisableArchiveScanning", "scope", "Archive", "ZIP, RAR und Ähnliche", true, true, true, true, @"Scan\DisableArchiveScanning", "AllowArchiveScanning"),
        Switch("mail", "DisableEmailScanning", "scope", "E-Mails", "Postfachdateien und Anhänge", false, true, true, policy: @"Scan\DisableEmailScanning", intune: "AllowEmailScanning"),
        Switch("removable", "DisableRemovableDriveScanning", "scope", "Wechseldatenträger", "Bei vollständigen Prüfungen", false, true, true, policy: @"Scan\DisableRemovableDriveScanning", intune: "AllowFullScanRemovableDriveScanning"),
        Switch("mapped", "DisableScanningMappedNetworkDrivesForFullScan", "scope", "Netzlaufwerke", "Bei vollständigen Prüfungen, kann lange dauern", false, true, true, policy: @"Scan\DisableScanningMappedNetworkDrivesForFullScan", intune: "AllowFullScanOnMappedNetworkDrives"),
        Switch("netfiles", "DisableScanningNetworkFiles", "scope", "Dateien im Netz", "Beim Öffnen von Freigaben", true, true, true, policy: @"Scan\DisableScanningNetworkFiles", intune: "AllowScanningNetworkFiles"),
        Switch("roles", "DisableAutoExclusions", "scope", "Automatische Ausnahmen für Serverrollen", "Microsoft nimmt damit selbst aus, was Active Directory, DNS und andere Rollen bremsen würde", true, true, policy: @"Exclusions\DisableAutoExclusions", server: true),

        Number("siginterval", "SignatureUpdateInterval", "definitions", "Suche alle", "0 überlässt es Windows", 0, 0, 24, "Stunden", @"Signature Updates\SignatureUpdateInterval", "SignatureUpdateInterval"),
        Choice("sigsource", "SignatureFallbackOrder", "definitions", "Quelle zuerst", "Klappt sie nicht, fragt Defender bei Microsoft", "MicrosoftUpdateServer", [new("MicrosoftUpdateServer", "Microsoft Update"), new("MMPC", "Microsoft direkt"), new("InternalDefinitionUpdateServer", "WSUS"), new("FileShares", "Freigabe im Netz")],
            policy: @"Signature Updates\FallbackOrder", intune: "SignatureUpdateFallbackOrder"),
        Free("sigshare", "SignatureDefinitionUpdateFileSharesSources", "definitions", "Freigabe mit Definitionen", @"Zum Beispiel „\\server\defender“", "text", @"Signature Updates\DefinitionUpdateFileSharesSources", "SignatureUpdateFileSharesSources"),
        Switch("sigmetered", "MeteredConnectionUpdates", "definitions", "Auch über getaktete Verbindungen", "Zum Beispiel über ein Handy", false, policy: @"Signature Updates\MeteredConnectionUpdates"),

        Choice("severe", "SevereThreatDefaultAction", "actions", "Schwerwiegend", "", "0", Action, policy: @"Threats\ThreatSeverityDefaultAction\5"),
        Choice("high", "HighThreatDefaultAction", "actions", "Hoch", "", "0", Action, policy: @"Threats\ThreatSeverityDefaultAction\4"),
        Choice("moderate", "ModerateThreatDefaultAction", "actions", "Mittel", "", "0", Action, policy: @"Threats\ThreatSeverityDefaultAction\2"),
        Choice("low", "LowThreatDefaultAction", "actions", "Niedrig", "", "0", Action, policy: @"Threats\ThreatSeverityDefaultAction\1"),
        Number("quarantine", "QuarantinePurgeItemsAfterDelay", "actions", "Quarantäne leeren nach", "0 behält alles", 90, 0, 365, "Tagen", @"Quarantine\PurgeItemsAfterDelay", "DaysToRetainCleanedMalware"),

        Choice("folders", "EnableControlledFolderAccess", "ransom", "Überwachter Ordnerzugriff", "Erst protokollieren lassen, sonst scheitern eigene Programme beim Speichern", "0",
            [new("0", "Aus"), new("2", "Nur protokollieren"), new("1", "Blockieren"), new("4", "Nur Datenträger, protokollieren"), new("3", "Nur Datenträger, blockieren")], ["0", "4", "2", "3", "1"], policy: @"Windows Defender Exploit Guard\Controlled Folder Access\EnableControlledFolderAccess", intune: "EnableControlledFolderAccess"),
        Free("folderlist", "ControlledFolderAccessProtectedFolders", "ransom", "Zusätzliche Ordner", "Dokumente, Bilder und Desktop sind immer dabei. Ein Ordner je Zeile", "list", @"Windows Defender Exploit Guard\Controlled Folder Access\ProtectedFolders", "ControlledFolderAccessProtectedFolders"),
        Free("folderapps", "ControlledFolderAccessAllowedApplications", "ransom", "Erlaubte Programme", "Ganzer Pfad, ein Programm je Zeile", "list", @"Windows Defender Exploit Guard\Controlled Folder Access\AllowedApplications", "ControlledFolderAccessAllowedApplications"),

        .. Asr.Select(r => Choice(AsrPrefix + r.Id, "AttackSurfaceReductionRules_Ids", "asr", r.Title, r.Basic ? "Von Microsoft für alle Geräte empfohlen" : "", "0", AsrModes, ["0", "2", "6", "1"], more: !r.Basic)),
        Free("asrskip", "AttackSurfaceReductionOnlyExclusions", "asr", "Ausnahmen nur für diese Regeln", "Ganzer Pfad, ein Eintrag je Zeile", "list", @"Windows Defender Exploit Guard\ASR\ASROnlyExclusions", "AttackSurfaceReductionOnlyExclusions", true),

        Switch("firstseen", "DisableBlockAtFirstSeen", "more", "Unbekannte Dateien kurz anhalten", "Bis die Cloud geantwortet hat", true, true, true, policy: @"Spynet\DisableBlockAtFirstSeen", more: true),
        Number("cloudwait", "CloudExtendedTimeout", "more", "Länger auf die Cloud warten", "Zusätzlich zu 10 Sekunden", 0, 0, 50, "Sekunden", @"MpEngine\MpBafsExtendedTimeout", "CloudExtendedTimeout", true),
        Choice("direction", "RealTimeScanDirection", "more", "Echtzeitschutz prüft", "", "0", [new("0", "Alle Dateien"), new("1", "Nur eingehende"), new("2", "Nur ausgehende")], ["2", "1", "0"], policy: @"Real-Time Protection\RealTimeScanDirection", intune: "RealTimeScanDirection", more: true),
        Switch("restorepoint", "DisableRestorePoint", "more", "Vor dem Bereinigen einen Wiederherstellungspunkt anlegen", "", false, true, policy: @"Scan\DisableRestorePoint", more: true),
        Switch("lowcpu", "EnableLowCpuPriority", "more", "Geplante Prüfung mit niedriger Priorität", "", false, policy: @"Scan\LowCpuPriority", intune: "EnableLowCPUPriority", more: true),
        Switch("battery", "EnableFullScanOnBatteryPower", "more", "Vollständige Prüfung auch im Akkubetrieb", "", false, more: true),
        Switch("random", "RandomizeScheduleTaskTimes", "more", "Startzeit leicht verschieben", "Damit nicht alle Geräte zugleich beginnen", true, policy: "RandomizeScheduleTaskTimes", more: true),
        Free("quicktime", "ScanScheduleQuickScanTime", "more", "Zusätzliche tägliche Schnellprüfung um", "00:00 = keine", "time", @"Scan\ScheduleQuickScanTime", "ScheduleQuickScanTime", true) with { Default = "00:00" },
        Number("history", "ScanPurgeItemsAfterDelay", "more", "Verlauf der Prüfungen behalten", "", 15, 0, 365, "Tage", @"Scan\PurgeItemsAfterDelay", more: true),
        Choice("ringplatform", "PlatformUpdatesChannel", "more", "Kanal für Updates des Programms", "", "0", Rings, more: true),
        Choice("ringengine", "EngineUpdatesChannel", "more", "Kanal für Updates der Prüfung", "", "0", Rings, more: true),
        Choice("ringdefinitions", "DefinitionUpdatesChannel", "more", "Kanal für Definitionen", "", "0", [Rings[0], Rings[3], Rings[4]], more: true),
        Choice("remotecrypt", "RemoteEncryptionProtectionConfiguredState", "more", "Schutz vor Verschlüsseln übers Netz", "", "0", Guards, ["4", "0", "2", "1"], more: true),
        Choice("bruteforce", "BruteForceProtectionConfiguredState", "more", "Schutz vor Kennwort-Raten", "", "0", Guards, ["4", "0", "2", "1"], more: true),
        Free("proxy", "ProxyServer", "more", "Proxy", "Zum Beispiel „http://proxy.example.com:8080“", "text", "ProxyServer", more: true),
        Free("proxypac", "ProxyPacUrl", "more", "Adresse der PAC-Datei", "", "text", "ProxyPacUrl", more: true),
        Free("proxybypass", "ProxyBypass", "more", "Ohne Proxy", "Eine Adresse je Zeile", "list", "ProxyBypass", more: true),
        .. new[] { ("http", "HTTP"), ("tls", "TLS"), ("dns", "DNS"), ("dnsovertcp", "DNS über TCP"), ("rdp", "Remotedesktop"), ("ssh", "SSH"), ("smtp", "SMTP"), ("ftp", "FTP") }
            .Select(p => Switch("net" + p.Item1, $"Disable{p.Item1 switch { "dnsovertcp" => "DnsOverTcp", var k => char.ToUpperInvariant(k[0]) + k[1..] }}Parsing", "more", $"Netzwerkprüfung: {p.Item2}", "", true, true, true, more: true)),
        Switch("hidden", "UILockdown", "more", "Defender am Gerät ausblenden", "Benutzer sehen die Oberfläche und Meldungen dann nicht", false, policy: @"UX Configuration\UILockdown", more: true),
    ];

    private static readonly Dictionary<string, DefenderSetting> ByKey = All.ToDictionary(s => s.Key);
    public static DefenderSetting? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var s) ? s : null;

    /// <summary>Bringt eine Eingabe in die gespeicherte Form.</summary>
    public static string Clean(DefenderSetting s, string? value)
    {
        var text = (value ?? "").Trim();
        return s.Type == "list" ? string.Join('\n', text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Trim('"')).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)) : text;
    }

    /// <summary>Warum der Wert nicht geht, null = in Ordnung. Erwartet den Wert aus <see cref="Clean"/>.</summary>
    public static string? Error(DefenderSetting s, string value)
    {
        if (value.Any(c => char.IsControl(c) && c != '\n') || s.Type != "list" && value.Contains('\n')) return $"{s.Title}: Der Wert enthält Zeichen, die nicht gehen.";
        return s.Type switch
        {
            "switch" => value is "0" or "1" ? null : $"{s.Title}: Hier gibt es nur An und Aus.",
            "choice" => s.Choices!.Any(c => c.Value == value) ? null : $"{s.Title}: Diesen Wert gibt es nicht.",
            // Zwischen 0 und 5 nimmt Windows beim Prozessor nichts an.
            "number" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= s.Min && n <= s.Max && !(s.Key == "scancpu" && n is > 0 and < 5) ? null : s.Key == "scancpu" ? $"{s.Title}: Möglich ist 0 oder 5 bis 100." : $"{s.Title}: Möglich ist {s.Min} bis {s.Max}.",
            "time" => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : $"{s.Title}: Hier fehlt eine Uhrzeit wie 12:30.",
            "list" => value.Split('\n') is var lines && lines.Length > MaxLines ? $"{s.Title}: Höchstens {MaxLines} Einträge sind möglich." : lines.Any(l => l.Length > MaxText) ? $"{s.Title}: Ein Eintrag ist zu lang." : null,
            _ => value.Length > MaxText ? $"{s.Title}: Der Wert ist zu lang." : null,
        };
    }

    /// <summary>Schützt „to“ schlechter als „from“? Ohne bekannten Wert zählt die Vorgabe von Windows.</summary>
    public static bool Weaker(DefenderSetting s, string? from, string to)
    {
        if (s.Strength is not { } order) return false;
        var (before, after) = (Rank(from ?? s.Default), Rank(to));
        return before >= 0 && after >= 0 && after < before;
        int Rank(string value) { for (var i = 0; i < order.Count; i++) if (order[i] == value) return i; return -1; }
    }

    /// <summary>Zwei Werte, die für Windows dasselbe bedeuten.</summary>
    public static bool Same(DefenderSetting s, string? a, string? b)
        => s.Type == "list" ? Lines(a).SetEquals(Lines(b)) : string.Equals(a ?? s.Default, b ?? s.Default, StringComparison.OrdinalIgnoreCase);
    private static HashSet<string> Lines(string? v) => new((v ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
}
