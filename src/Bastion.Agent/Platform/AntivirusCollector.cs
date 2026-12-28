using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>
/// Reiter „Virenscanner“ (ab 0.100.0). Auf Clients zählt das Sicherheitscenter von Windows, auf Servern gibt es das nicht: Dort meldet sich Defender selbst, andere
/// Virenscanner erkennt der Agent an Dateitreiber, Dienst und installiertem Programm. Zu jeder Angabe steht dabei, woher sie kommt.
/// </summary>
public static class AntivirusCollector
{
    internal const string DefenderScope = @"\\.\root\Microsoft\Windows\Defender";
    private const string Policies = @"SOFTWARE\Policies\Microsoft\Windows Defender", Local = @"SOFTWARE\Microsoft\Windows Defender";
    /// <summary>Gruppe, in der sich Virenscanner bei Windows eintragen: Höhe 320000 bis 329999.</summary>
    private const string FilterGroup = "FSFilter Anti-Virus";

    /// <summary>Ein Eintrag im Sicherheitscenter.</summary>
    /// <param name="Gone">Die Programmdatei dazu gibt es nicht mehr.</param>
    internal sealed record Registered(string Name, bool Active, bool Outdated, bool Gone);
    internal sealed record Filter(string Name, string? Title, bool Running);
    internal sealed record Program(string Name, string? Version, string? Folder);

    /// <summary>Alles, woran sich ein Virenscanner erkennen lässt.</summary>
    /// <param name="Center">null = Windows Server, dort gibt es kein Sicherheitscenter.</param>
    internal sealed record Traces(IReadOnlyList<Registered>? Center, IReadOnlyList<ServiceDto> Services, IReadOnlyList<Filter> Filters, IReadOnlyList<Program> Programs);

    /// <summary>Was Defender über sich sagt.</summary>
    internal sealed record DefenderFacts(string? Version, bool Enabled, bool Realtime, string? Mode, string? Definitions, DateTimeOffset? DefinitionsUtc);

    /// <returns>null, wenn es das auf diesem System nicht gibt.</returns>
    public static AntivirusStateDto? Collect() => OperatingSystem.IsWindows() ? Windows() : null;

    [SupportedOSPlatform("windows")]
    private static AntivirusStateDto Windows()
    {
        var server = DeviceHealth.IsServer() == true;
        var traces = new Traces(server ? null : Try(Center, []), ServiceRows(), Filters(), Programs());
        var installed = traces.Services.Any(s => s.Name.Equals("WinDefend", StringComparison.OrdinalIgnoreCase));
        var (state, facts, threats) = installed ? Defender() : (null, null, []);
        var products = Products(traces, facts, installed, state, server);
        // Prüfen beide, bremst das. Auf Clients regelt Windows das selbst.
        var other = facts is { Enabled: true } && state?.Mode is null or "Normal" ? products.FirstOrDefault(p => p.Id != AvArea.Defender && p.State is "active" or "running" && AntivirusVendors.All.Any(v => v.Id == p.Id && v.Drivers.Length > 0))?.Name : null;
        return new(products, state, threats, Searched(traces, installed), server, server ? other : null, AntivirusActions.Current);
    }

    // ---------- Erkennen ----------

    internal static List<AvProductDto> Products(Traces t, DefenderFacts? defender, bool installed, DefenderStateDto? state, bool server)
    {
        var list = new List<AvProductDto>();
        var center = t.Center?.Where(c => !SecurityCollector.IsDefender(c.Name)).ToList() ?? [];
        var used = new HashSet<Registered>();
        foreach (var vendor in AntivirusVendors.All)
        {
            var services = t.Services.Where(s => vendor.Service(s.Name)).ToList();
            var filters = t.Filters.Where(f => vendor.Driver(f.Name)).ToList();
            var program = t.Programs.FirstOrDefault(p => vendor.Named(p.Name));
            var entry = center.Where(c => vendor.Named(c.Name) || AntivirusVendors.OfName(c.Name) == vendor).OrderByDescending(c => c.Active).FirstOrDefault();
            if (services.Count == 0 && filters.Count == 0 && program is null && entry is null) continue;
            foreach (var c in center.Where(c => AntivirusVendors.OfName(c.Name) == vendor)) used.Add(c);
            list.Add(Foreign(vendor.Id, entry?.Name ?? program?.Name ?? vendor.Title, vendor.Maker, program?.Version, entry, services, filters, program, vendor));
        }
        // Angemeldet, aber von einem Hersteller, den Bastion nicht kennt.
        foreach (var c in center.Where(c => !used.Contains(c))) list.Add(Foreign("center:" + c.Name, c.Name, null, t.Programs.FirstOrDefault(p => p.Name.StartsWith(c.Name, StringComparison.OrdinalIgnoreCase))?.Version, c, [], [], null, null));
        foreach (var f in t.Filters.Where(f => !AntivirusVendors.All.Any(v => v.Driver(f.Name)) && f.Running)) if (list.Count == 0) list.Add(Foreign("driver:" + f.Name, f.Title ?? f.Name, null, null, null, [], [f], null, null));
        var protects = list.FirstOrDefault(p => p.State is "active" or "running");
        list.Insert(protects is not null && defender is not { Enabled: true, Realtime: true } ? 1 + list.IndexOf(protects) : 0, DefenderProduct(defender, installed, state, server, protects?.Name));
        return [.. list.OrderBy(p => p.State is "active" or "running" ? 0 : p.State is "rest" or "missing" ? 2 : 1).Take(12)];
    }

    private static AvProductDto Foreign(string id, string name, string? maker, string? version, Registered? entry, List<ServiceDto> services, List<Filter> filters, Program? program, AntivirusVendor? vendor)
    {
        var service = services.FirstOrDefault(s => s.Status == "running") ?? services.FirstOrDefault();
        var driver = filters.FirstOrDefault(f => f.Running) ?? filters.FirstOrDefault();
        var (runs, loaded) = (service?.Status == "running", driver?.Running == true);
        var state = entry is not null ? entry.Active ? "active" : runs ? "off" : entry.Gone || program is null && service is null ? "rest" : "off" : runs || loaded ? "running" : "off";
        var sources = new List<string>();
        if (entry is not null) sources.Add("Sicherheitscenter");
        if (entry is null && driver is not null) sources.Add("Dateitreiber");
        if (entry is null && service is not null) sources.Add("Dienst");
        if (entry is null && program is not null) sources.Add("installiertes Programm");
        var facts = new List<AvFactDto>();
        if (service is not null) facts.Add(new("Dienst", $"{(string.IsNullOrEmpty(service.DisplayName) ? service.Name : service.DisplayName)} {(runs ? "läuft" : "läuft nicht")}"));
        if (driver is not null) facts.Add(new("Dateitreiber", $"{driver.Name} {(loaded ? "ist geladen" : "ist nicht geladen")}"));
        if (entry is null && state == "running") facts.Add(new("Echtzeitschutz", $"Nicht bekannt, das zeigt nur {(vendor is null ? "das Programm selbst" : vendor.Console.StartsWith("der ", StringComparison.Ordinal) ? "die " + vendor.Console[4..] : vendor.Console)}"));
        var can = vendor is not null && state is "active" or "running" ? ForeignScanners.Can(vendor!.Id, program?.Folder) : [];
        facts.Add(new("Steuerung aus Bastion", can switch { ["scan", "update"] => $"Prüfen und aktualisieren. Einstellungen in {vendor!.Console}.", ["scan"] => $"Prüfen. Einstellungen in {vendor!.Console}.", _ => $"Keine, das geht nur in {vendor?.Console ?? "seinem eigenen Programm"}." }));
        return new(id, name, maker, version, state, entry?.Active, entry is null ? null : entry.Outdated ? "Veraltet laut Windows" : "Aktuell laut Windows", null, entry?.Outdated, string.Join(", ", sources), state switch
        {
            "rest" => $"{name} ist noch im Sicherheitscenter eingetragen, das Programm gibt es auf dem Gerät aber nicht mehr. Der Eintrag zählt nicht als Schutz.",
            "off" when entry is not null => "Das Programm ist da, meldet seinen Schutz aber als ausgeschaltet.",
            "off" => "Das Programm ist installiert, sein Dienst läuft aber nicht.",
            _ => null,
        }, can.Count > 0 ? can : null, facts);
    }

    private static AvProductDto DefenderProduct(DefenderFacts? d, bool installed, DefenderStateDto? state, bool server, string? other)
    {
        const string Name = "Microsoft Defender", Maker = "Microsoft";
        var source = server ? "Defender selbst (Windows Server hat kein Sicherheitscenter)" : "Sicherheitscenter und Defender selbst";
        if (!installed) return new(AvArea.Defender, Name, Maker, null, "missing", false, Source: "Dienste von Windows", Why: server ? "Das Feature ist auf diesem Server nicht installiert. Im Server-Manager lässt es sich wieder hinzufügen, danach ist ein Neustart nötig." : "Der Dienst von Defender fehlt auf diesem Gerät.");
        if (d is not { Enabled: true })
            return new(AvArea.Defender, Name, Maker, d?.Version, "off", false, Source: source, Why: other is not null ? server ? $"Defender ist aus, {other} läuft." : $"Windows schaltet Defender von selbst ab, solange {other} schützt. Das ist richtig so." : "Defender ist ausgeschaltet, und Bastion hat keinen anderen Virenscanner gefunden, der schützt.");
        var passive = Passive(d.Mode);
        return new(AvArea.Defender, Name, Maker, d.Version, passive ? "passive" : d.Realtime ? "active" : "off", d.Realtime, d.Definitions, d.DefinitionsUtc, SecurityCollector.IsOutdated(d.DefinitionsUtc, DateTimeOffset.UtcNow), source,
            passive ? "Defender läuft nur nebenbei: Er prüft auf Anfrage, den Schutz übernimmt ein anderer Virenscanner." : d.Realtime ? null : state?.PausedUntil is not null ? "Der Echtzeitschutz ist auf Zeit ausgeschaltet. Der Agent schaltet ihn selbst wieder ein." : "Der Echtzeitschutz ist aus.", ["scan", "update"]);
    }

    /// <summary>Wo ein Virenscanner installiert ist, für seine Befehlszeile.</summary>
    [SupportedOSPlatform("windows")]
    internal static string? FolderOf(string vendor) => AntivirusVendors.All.FirstOrDefault(v => v.Id == vendor) is { } known ? Programs().FirstOrDefault(p => known.Named(p.Name))?.Folder : null;

    internal static bool Passive(string? mode) => mode is not null && (mode.Contains("Passive", StringComparison.OrdinalIgnoreCase) || mode.Contains("SxS", StringComparison.OrdinalIgnoreCase) || mode.Contains("EDR", StringComparison.OrdinalIgnoreCase));

    private static List<string> Searched(Traces t, bool installed) =>
    [
        t.Center is null ? "Sicherheitscenter: gibt es auf Windows Server nicht" : t.Center.Count == 0 ? "Sicherheitscenter: kein Eintrag" : $"Sicherheitscenter: {string.Join(", ", t.Center.Select(c => c.Name).Take(8))}",
        $"Microsoft Defender: {(installed ? "installiert" : "nicht installiert")}",
        t.Filters.Count == 0 ? "Dateitreiber für Virenscanner: keiner eingetragen" : $"Dateitreiber für Virenscanner: {string.Join(", ", t.Filters.Select(f => f.Name + (f.Running ? "" : " (nicht geladen)")).Take(8))}",
        t.Services.Where(s => AntivirusVendors.OfService(s.Name) is not null).Select(s => s.Name).Take(8).ToList() is { Count: > 0 } known ? $"Dienste bekannter Hersteller: {string.Join(", ", known)}" : "Dienste bekannter Hersteller: keiner gefunden",
        t.Programs.Where(p => AntivirusVendors.All.Any(v => v.Named(p.Name))).Select(p => p.Name).Take(8).ToList() is { Count: > 0 } names ? $"Installierte Programme: {string.Join(", ", names)}" : "Installierte Programme: keins erkannt",
    ];

    // ---------- Windows fragen ----------

    [SupportedOSPlatform("windows")]
    private static List<Registered> Center()
        => Query(@"\\.\root\SecurityCenter2", "SELECT displayName, productState, pathToSignedProductExe FROM AntiVirusProduct", o =>
        {
            var (active, outdated) = SecurityCollector.ProductState(Convert.ToUInt32(o["productState"] ?? 0u));
            return new Registered(o.Text("displayName")?.Trim() ?? "Unbekannt", active, outdated, Gone(o.Text("pathToSignedProductExe")));
        }).OrderByDescending(c => c.Active).DistinctBy(c => c.Name).ToList();

    [SupportedOSPlatform("windows")]
    private static bool Gone(string? path) => ExePath(path) is { } file && !File.Exists(file);

    /// <summary>Der Pfad zur Programmdatei, ohne Anführungszeichen und Schalter. null, wenn dort keine Datei steht, etwa „windowsdefender://“.</summary>
    internal static string? ExePath(string? path)
    {
        var text = Environment.ExpandEnvironmentVariables(path ?? "").Trim();
        if (text.StartsWith('"')) text = text[1..].Split('"')[0];
        var end = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return end > 0 && text.Length > 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' ? text[..(end + 4)] : null;
    }

    [SupportedOSPlatform("windows")]
    private static List<ServiceDto> ServiceRows()
        => Try(() => Query(@"\\.\root\CIMV2", "SELECT Name, DisplayName, State FROM Win32_Service", o => new ServiceDto(o.Text("Name") ?? "", o.Text("DisplayName") ?? "", string.Equals(o.Text("State"), "Running", StringComparison.OrdinalIgnoreCase) ? "running" : "stopped", "", 0, null)), []);

    /// <summary>Dateitreiber aller Virenscanner außer dem von Defender. Die Gruppe steht am Dienst, bei manchen nur die Höhe an der Instanz.</summary>
    [SupportedOSPlatform("windows")]
    private static List<Filter> Filters()
    {
        var found = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            foreach (var name in root?.GetSubKeyNames() ?? [])
            {
                using var key = root!.OpenSubKey(name);
                if (key?.GetValue("Type") is not 2) continue;
                using var instances = key.OpenSubKey("Instances");
                var high = instances?.GetSubKeyNames().Select(i => { using var x = instances.OpenSubKey(i); return x?.Text("Altitude"); }).FirstOrDefault(a => IsAntivirus(a));
                if ((string.Equals(key.Text("Group"), FilterGroup, StringComparison.OrdinalIgnoreCase) || high is not null || AntivirusVendors.All.Any(v => v.Driver(name))) && !name.Equals("WdFilter", StringComparison.OrdinalIgnoreCase))
                    found[name] = key.Text("DisplayName") is { Length: > 0 } title && title[0] != '@' ? title : null;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Gaps.Note(); }
        if (found.Count == 0) return [];
        var running = Try(() => Query(@"\\.\root\CIMV2", "SELECT Name, State FROM Win32_SystemDriver WHERE State = 'Running'", o => o.Text("Name") ?? ""), []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. found.Select(f => new Filter(f.Key, f.Value, running.Contains(f.Key))).OrderByDescending(f => f.Running).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    internal static bool IsAntivirus(string? altitude) => decimal.TryParse(altitude, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var at) && at is >= 320000 and < 330000;

    [SupportedOSPlatform("windows")]
    private static List<Program> Programs()
    {
        var list = new List<Program>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            try
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var root = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var name in root?.GetSubKeyNames() ?? [])
                {
                    using var key = root!.OpenSubKey(name);
                    if (key?.Text("DisplayName") is { Length: > 0 } title && key.GetValue("SystemComponent") is not 1) list.Add(new(title, key.Text("DisplayVersion"), key.Text("InstallLocation")));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Gaps.Note(); }
        return [.. list.DistinctBy(p => p.Name)];
    }

    // ---------- Defender ----------

    [SupportedOSPlatform("windows")]
    private static (DefenderStateDto? State, DefenderFacts? Facts, List<AvThreatDto> Threats) Defender()
    {
        var status = Try(() => Query(DefenderScope, "SELECT * FROM MSFT_MpComputerStatus", Table).FirstOrDefault(), null);
        if (status is null) return (null, null, []);
        bool On(string name) => status.GetValueOrDefault(name) is true;
        var facts = new DefenderFacts(status.GetValueOrDefault("AMProductVersion") as string, On("AntivirusEnabled"), On("RealTimeProtectionEnabled"), status.GetValueOrDefault("AMRunningMode") as string, status.GetValueOrDefault("AntivirusSignatureVersion") as string, Time(status.GetValueOrDefault("AntivirusSignatureLastUpdated")));
        var read = ReadPreference();
        var values = read is null ? new Dictionary<string, string>() : Values(n => read.TryGetValue(n, out var v) ? (true, v) : (false, null), DeviceHealth.IsServer() == true);
        var tamper = status.TryGetValue("IsTamperProtected", out var protectedNow) ? protectedNow as bool? : null;
        var own = Try(() => Exclusions(Local), []);
        return (new(facts.Enabled, facts.Mode, tamper, values, Locks(values, tamper == true), Time(status.GetValueOrDefault("QuickScanEndTime")), Time(status.GetValueOrDefault("FullScanEndTime")),
            AntivirusActions.PausedUntil, On("RebootRequired"), own, DefenderActions.CentralOnly()), facts, AllowedSince.Mark(Try(Threats, []), read is null ? new HashSet<string>() : Allowed(read), AllowedSince.Read()));
    }

    /// <summary>6 = zulassen. So zählt Defender seine Aktionen, 9 („nichts tun“) meldet weiter.</summary>
    private const string AllowAction = "6";

    /// <summary>Nummern der Schadsoftware, die bei Defender als zugelassen eingetragen ist. null, wenn Defender nicht antwortet.</summary>
    [SupportedOSPlatform("windows")]
    internal static HashSet<string>? Allowed() => ReadPreference() is { } read ? Allowed(read) : null;

    internal static HashSet<string> Allowed(IReadOnlyDictionary<string, object?> preference)
        => Array(preference.GetValueOrDefault("ThreatIDDefaultAction_Ids")).Zip(Array(preference.GetValueOrDefault("ThreatIDDefaultAction_Actions"))).Where(p => p.Second == AllowAction).Select(p => p.First).ToHashSet(StringComparer.Ordinal);

    /// <summary>Alle Einstellungen, wie Windows sie führt. null, wenn Defender nicht antwortet.</summary>
    [SupportedOSPlatform("windows")]
    internal static Dictionary<string, object?>? ReadPreference() => Try(() => Query(DefenderScope, "SELECT * FROM MSFT_MpPreference", Table).FirstOrDefault(), null);

    /// <summary>Werte je Schlüssel aus <see cref="DefenderSettings"/>. Was es auf diesem Gerät nicht gibt, fehlt.</summary>
    /// <param name="read">Name → vorhanden und Wert.</param>
    internal static Dictionary<string, string> Values(Func<string, (bool There, object? Value)> read, bool server)
    {
        var values = new Dictionary<string, string>();
        var (rulesThere, ids) = read("AttackSurfaceReductionRules_Ids");
        var actions = Array(read("AttackSurfaceReductionRules_Actions").Value);
        var rules = Array(ids).Zip(actions).DistinctBy(p => p.First, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.First.Trim('{', '}'), p => p.Second, StringComparer.OrdinalIgnoreCase);
        foreach (var s in DefenderSettings.All)
        {
            if (s.Server && !server) continue;
            if (s.Key.StartsWith(DefenderSettings.AsrPrefix, StringComparison.Ordinal))
            {
                // 5 = nicht eingerichtet
                if (rulesThere) values[s.Key] = rules.GetValueOrDefault(s.Key[DefenderSettings.AsrPrefix.Length..]) is { Length: > 0 } mode && mode != "5" ? mode : "0";
                continue;
            }
            var (there, value) = read(s.Name);
            if (there) values[s.Key] = Value(s, value);
        }
        return values;
    }

    internal static string Value(DefenderSetting s, object? value) => s.Type switch
    {
        "switch" => value is bool on ? on != s.Invert ? "1" : "0" : s.Default,
        "list" => string.Join('\n', Array(value)),
        "time" => Clock(value) ?? s.Default,
        "choice" when s.Key == "sigsource" => value?.ToString()?.Trim('{', '}').Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } first ? s.Choices!.FirstOrDefault(c => c.Value.Equals(first, StringComparison.OrdinalIgnoreCase))?.Value ?? s.Default : s.Default,
        "text" => CleanText.Of(value?.ToString())?.Trim() ?? "",
        _ => value is null ? s.Default : Convert.ToString(value, CultureInfo.InvariantCulture) ?? s.Default,
    };

    /// <summary>WMI führt Uhrzeiten als Dauer „00000000123000.000000:000“ oder als Zeitpunkt.</summary>
    internal static string? Clock(object? value)
    {
        if (value is TimeSpan span) return $"{span.Hours:00}:{span.Minutes:00}";
        if (value is DateTime date) return date.ToString("HH:mm", CultureInfo.InvariantCulture);
        return value is string { Length: >= 14 } text && text[8..12].All(char.IsAsciiDigit) ? $"{text[8..10]}:{text[10..12]}" : null;
    }

    private static string[] Array(object? value) => value is System.Collections.IEnumerable list and not string ? [.. list.Cast<object?>().Select(x => CleanText.Of(Convert.ToString(x, CultureInfo.InvariantCulture)) ?? "").Where(x => x.Length > 0)] : [];

    /// <summary>Wer einen Wert festhält. Eine Richtlinie sperrt ganz, der Manipulationsschutz nur das Abschwächen.</summary>
    [SupportedOSPlatform("windows")]
    internal static Dictionary<string, string> Locks(IReadOnlyDictionary<string, string> values, bool tamper)
    {
        var locks = new Dictionary<string, string>();
        using var intune = Open(Policies + @"\Policy Manager");
        var (fromIntune, rules) = (Areas.IntuneRules(intune?.Text("ASRRules")).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        using (var asr = Open(Policies + @"\Windows Defender Exploit Guard\ASR\Rules")) foreach (var id in asr?.GetValueNames() ?? []) rules.Add(id.Trim('{', '}'));
        foreach (var s in DefenderSettings.All.Where(s => values.ContainsKey(s.Key)))
        {
            var id = s.Key.StartsWith(DefenderSettings.AsrPrefix, StringComparison.Ordinal) ? s.Key[DefenderSettings.AsrPrefix.Length..] : null;
            if (id is not null ? rules.Contains(id) : s.Policy is not null && InPolicy(s)) locks[s.Key] = "policy";
            else if (id is not null ? fromIntune.Contains(id) : s.Intune is not null && intune?.GetValue(s.Intune) is not null) locks[s.Key] = "intune";
            else if (tamper && s.Tamper) locks[s.Key] = "tamper";
        }
        return locks;
    }

    [SupportedOSPlatform("windows")]
    private static bool InPolicy(DefenderSetting s)
    {
        var full = $@"{Policies}\{s.Policy}";
        if (s.Type == "list") { using var list = Open(full); return list?.ValueCount > 0; }
        var at = full.LastIndexOf('\\');
        using var key = Open(full[..at]);
        return key?.GetValue(full[(at + 1)..]) is not null;
    }

    /// <summary>Eigene Ausnahmen am Gerät als „Art|Wert“.</summary>
    [SupportedOSPlatform("windows")]
    internal static List<string> Exclusions(string root)
    {
        var list = new List<string>();
        foreach (var (folder, kind) in new[] { ("Paths", DefenderExclusions.Path), ("Extensions", DefenderExclusions.Extension), ("Processes", DefenderExclusions.Process) })
        {
            using var key = Open($@"{root}\Exclusions\{folder}");
            foreach (var name in key?.GetValueNames() ?? []) if (CleanText.Of(name) is { Length: > 0 } value) list.Add($"{kind}|{value}");
        }
        return [.. list.Take(AvArea.MaxExclusions)];
    }

    [SupportedOSPlatform("windows")]
    internal static RegistryKey? Open(string path)
    {
        try { return Registry.LocalMachine.OpenSubKey(path); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    // ---------- Funde ----------

    [SupportedOSPlatform("windows")]
    private static List<AvThreatDto> Threats()
    {
        var known = Query(DefenderScope, "SELECT * FROM MSFT_MpThreat", Table).Where(t => t.GetValueOrDefault("ThreatID") is not null).DistinctBy(t => Text(t, "ThreatID")).ToDictionary(t => Text(t, "ThreatID"));
        return Query(DefenderScope, "SELECT * FROM MSFT_MpThreatDetection", Table).Select(d => Threat(d, known.GetValueOrDefault(Text(d, "ThreatID")), Time)).OrderByDescending(t => t.FoundUtc).Take(AvArea.MaxThreats).ToList();
    }

    private static string Text(IReadOnlyDictionary<string, object?> row, string name) => CleanText.Of(Convert.ToString(row.GetValueOrDefault(name), CultureInfo.InvariantCulture)) ?? "";

    /// <param name="d">Zeile aus MSFT_MpThreatDetection.</param>
    /// <param name="t">Zeile aus MSFT_MpThreat, null = Windows kennt den Namen nicht mehr.</param>
    internal static AvThreatDto Threat(IReadOnlyDictionary<string, object?> d, IReadOnlyDictionary<string, object?>? t, Func<object?, DateTimeOffset?> time)
    {
        int Number(IReadOnlyDictionary<string, object?>? row, string name) => int.TryParse(row is null ? "" : Text(row, name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var status = Number(d, "ThreatStatusID");
        var error = Number(d, "ThreatStatusErrorCode");
        var active = t?.GetValueOrDefault("IsActive") is true;
        var state = status switch { 2 => "cleaned", 3 => "quarantine", 4 => "removed", 5 => "allowed", 6 => "blocked", _ => "open" };
        // „Gefunden“ bleibt manchmal stehen, obwohl die Datei weg ist. Ob noch etwas offen ist, weiß die Liste der Bedrohungen.
        // Bei den übrigen Ständen, etwa „wiederhergestellt“ (7) oder „Entfernen gescheitert“ (103), ist nur bekannt, dass nichts mehr aktiv ist.
        if (state == "open" && t is not null && !active) state = status is 0 or 1 ? "removed" : "gone";
        var files = Array(d.GetValueOrDefault("Resources")).Select(File_).ToList();
        return new AvThreatDto(Text(d, "DetectionID"), Text(d, "ThreatID"), t is null || Text(t, "ThreatName") is not { Length: > 0 } name ? $"Bedrohung {Text(d, "ThreatID")}" : name, Number(t, "SeverityID"), time(d.GetValueOrDefault("InitialDetectionTime")), state, files,
            Text(d, "DomainUser") is { Length: > 0 } user ? user : null, Text(d, "ProcessName") is { Length: > 0 } process && process != "Unknown" ? process : null,
            Number(d, "DetectionSourceTypeID") switch { 1 => "eine Prüfung von Hand", 2 => "das System", 3 => "den Echtzeitschutz", 4 => "die Prüfung von Downloads", 5 => "die Netzwerkprüfung", 7 => "den Schutz beim Start", _ => null },
            error != 0 ? "0x" + unchecked((uint)error).ToString("X8", CultureInfo.InvariantCulture) : null, time(d.GetValueOrDefault("LastThreatStatusChangeTime"))).Tidy();
    }

    /// <summary>„file:_C:\Pfad\datei.exe“ und Ähnliches. Bei Containern steht hinter „->“ die Datei darin.</summary>
    internal static string File_(string resource)
    {
        var at = resource.IndexOf(":_", StringComparison.Ordinal);
        return at is > 0 and < 24 ? resource[(at + 2)..] : resource;
    }

    // ---------- Hilfen ----------

    [SupportedOSPlatform("windows")]
    private static Dictionary<string, object?> Table(ManagementBaseObject o)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in o.Properties) row[p.Name] = p.Value is string s ? CleanText.Of(s) : p.Value;
        return row;
    }

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? Time(object? value)
    {
        if (value is not string { Length: > 14 } s) return null;
        try { var t = ManagementDateTimeConverter.ToDateTime(s); return t.Year < 2000 ? null : new DateTimeOffset(t).ToUniversalTime(); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static List<T> Query<T>(string scope, string wql, Func<ManagementBaseObject, T> map)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(30) });
        using var results = searcher.Get();
        var list = new List<T>();
        foreach (var o in results) using (o) list.Add(map(o));
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static T Try<T>(Func<T> query, T fallback)
    {
        try { return query(); }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            if (Gaps.Passing(ex)) Gaps.Note();
            else SystemInventory.Notice?.Invoke("Virenscanner", ex.Message);
            return fallback;
        }
    }
}
