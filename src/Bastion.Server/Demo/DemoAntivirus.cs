using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Defender;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Reiter „Virenscanner“ und Seite „Windows Defender“ in der Demo (ab 0.100.0). Ein Teil der Geräte hat einen erfundenen fremden Virenscanner, damit alle Fälle zu sehen sind.</summary>
internal static class DemoAntivirus
{
    private const string Foreign = "Beispiel Endpoint Security", ForeignMaker = "Beispiel Sicherheit GmbH", Product = "4.18.26110.10", LogisticsSite = "Demo Logistik AG";

    private static readonly DefenderRule Everywhere = new()
    {
        Values = new Dictionary<string, string>
        {
            [DefenderSettings.Realtime] = "1", ["behavior"] = "1", ["downloads"] = "1", ["cloud"] = "2", ["pua"] = "1", ["network"] = "2", ["scankind"] = "1", ["scanday"] = "0", ["scantime"] = "12:30", ["scancpu"] = "30", ["scanfresh"] = "1", ["siginterval"] = "4", ["quarantine"] = "30",
        },
        Exclusions = [new(DefenderExclusions.Path, @"D:\Backup\Zwischenablage", null), new(DefenderExclusions.Extension, "vhdx", "Virtuelle Festplatten")],
    };
    private static readonly DefenderRule Logistics = new() { Values = new Dictionary<string, string> { ["cloudlevel"] = "2", ["network"] = "1", ["scantime"] = "18:00" }, Exclusions = [new(DefenderExclusions.Path, @"D:\Lagersoftware\Datenbank", "Wunsch des Herstellers")] };
    private static readonly DefenderRule Terminal = new() { Values = new Dictionary<string, string> { ["scantime"] = "02:00" }, Exclusions = [new(DefenderExclusions.Path, @"C:\Temp", null)] };

    private static bool IsLogistics(DemoMachine m) => DemoData.Places[m.Site].Customer == LogisticsSite;
    private static DefenderPlan Plan(DemoMachine m) => DefenderPlan.Merge([.. m.Name == "DO-TS-01" ? new[] { (Terminal, new DefenderOrigin(DefenderOrigin.Device, m.Id, m.Name)) } : [], .. IsLogistics(m) ? new[] { (Logistics, new DefenderOrigin(DefenderOrigin.Customer, null, LogisticsSite)) } : [], (Everywhere, DefenderOrigin.Global)]);

    /// <summary>Vorgaben für alle, einen Kunden und ein Gerät.</summary>
    public static async Task SeedAsync(BastionDbContext db, CancellationToken ct = default)
    {
        db.Settings.Add(new() { Key = DefenderRules.Key, Value = Everywhere.Clean().ToJson()! });
        foreach (var c in db.Customers.Local.Where(c => c.Name == LogisticsSite)) c.DefenderRuleJson = Logistics.Clean().ToJson();
        foreach (var a in db.Agents.Local.Where(a => a.Hostname == "DO-TS-01")) a.DefenderRuleJson = Terminal.Clean().ToJson();
        await db.SaveChangesAsync(ct);
    }

    private static bool Protected(DemoMachine m) => m.Index % 8 == 3 && !m.IsServer;
    /// <summary>Auf diesem Server wurde das Defender-Feature entfernt.</summary>
    private static bool Removed(DemoMachine m) => m.Has("exchange");
    private static bool Doubled(DemoMachine m) => m.Has("iis") && m.Has("sql");

    public static AntivirusStateDto State(DemoMachine m, DateTimeOffset now, JsonArray own)
    {
        if (m.Mac) return new([new("xprotect", "XProtect", "Apple", "5327", "active", null, null, now.AddDays(-6), Source: "macOS (fest eingebaut)", Facts: [new("Gatekeeper", "An"), new("Systemschutz (SIP)", "An"), new("Steuerung aus Bastion", "Keine, macOS aktualisiert und prüft selbst")])]);
        if (!m.Windows) return m.Has("docker") || m.Has("proxmox") ? new([], Searched: ["ClamAV: nicht installiert", "Dienste bekannter Hersteller: keiner gefunden", "Installierte Pakete: keins erkannt"])
            : new([new("clamav", "ClamAV", "Cisco Talos", "1.5.1", "demand", false, "27862", now.AddHours(-5), false, "Paket und Dienst", Can: ["scan", "update"], Facts: [new("Dienst clamav-freshclam", "Läuft, holt die Definitionen"), new("Echtzeitschutz", "Aus (clamonacc läuft nicht)"), new("Steuerung aus Bastion", "Prüfen und aktualisieren")])]);

        var products = new List<AvProductDto>();
        var other = Protected(m) || Removed(m) || Doubled(m);
        if (other)
        {
            var facts = new List<AvFactDto>();
            if (m.IsServer) facts.AddRange([new("Dienst", "Beispiel Security Service läuft"), new("Dateitreiber", "bspfilter ist geladen"), new("Echtzeitschutz", "Nicht bekannt, das zeigt nur die Konsole des Herstellers")]);
            facts.Add(new("Steuerung aus Bastion", "Keine, das geht nur in der Konsole des Herstellers."));
            products.Add(new("example", m.IsServer ? "Beispiel Server Security" : Foreign, ForeignMaker, "12.1.2057.0", m.IsServer ? "running" : "active", m.IsServer ? null : true, null, null, m.IsServer ? null : false, m.IsServer ? "Dateitreiber, Dienst und installiertes Programm" : "Sicherheitscenter", Facts: facts));
        }
        if (Protected(m) && m.Laptop) products.Add(new("center:Altes Beispiel Antivirus", "Altes Beispiel Antivirus", null, null, "rest", false, Source: "Sicherheitscenter", Why: "Das Programm steht noch im Sicherheitscenter, auf dem Gerät gibt es es aber nicht mehr. Der Eintrag zählt nicht als Schutz."));
        var active = !Protected(m) && !Removed(m);
        var (old, defined) = (m.Behind > 1, now.AddHours(m.Behind > 1 ? -210 : -2 - m.Index % 5));
        DefenderStateDto? defender = null;
        if (Removed(m)) products.Add(new(AvArea.Defender, "Microsoft Defender", "Microsoft", null, "missing", false, Source: "Windows-Features", Why: "Das Feature ist auf diesem Server nicht installiert. Es lässt sich im Server-Manager wieder hinzufügen, danach ist ein Neustart nötig."));
        else
        {
            products.Insert(active ? 0 : 1, new(AvArea.Defender, "Microsoft Defender", "Microsoft", Product, active ? "active" : "off", active, active ? old ? "1.459.310.0" : "1.467.65.0" : null, active ? defined : null, active ? old : null,
                m.IsServer ? "Defender selbst (Windows Server hat kein Sicherheitscenter)" : "Sicherheitscenter und Defender selbst", active ? null : $"Windows schaltet Defender von selbst ab, solange {Foreign} schützt. Das ist richtig so.", active ? ["scan", "update"] : null));
            var plan = Plan(m);
            var values = DefenderSettings.All.Where(s => !s.Server || m.IsServer).ToDictionary(s => s.Key, s => plan.Values.GetValueOrDefault(s.Key)?.Value ?? s.Default);
            var locks = new Dictionary<string, string>();
            foreach (var key in DefenderSettings.All.Where(s => s.Tamper && !m.IsServer).Select(s => s.Key)) locks[key] = "tamper";
            // In der Domäne kommen die Regeln für die Angriffsfläche aus einer Gruppenrichtlinie, passend zum Bereich „Härtung“.
            if (m.Joined) foreach (var rule in DefenderSettings.Asr) (values[DefenderSettings.AsrPrefix + rule.Id], locks[DefenderSettings.AsrPrefix + rule.Id]) = (m.Behind == 0 ? "1" : "2", "policy");
            if (m is { Joined: true, IsServer: true } && m.Has("dc")) (values["cloud"], locks["cloud"], values["scancpu"], locks["scancpu"]) = ("1", "policy", "50", "policy");
            defender = new(active, active ? "Normal" : "Not running", !m.IsServer, values, locks, active ? now.Date.AddHours(-11.5) : null, active && m.Index % 4 != 1 ? now.Date.AddDays(-8).AddHours(2) : null, null, false, [.. plan.Exclusions.Select(x => x.Entry.Key), .. own.Where(r => !ByPolicy(r)).Select(r => $"{Kinds.First(k => DefenderExclusions.Label(k) == r!["kind"]!.ToString())}|{r!["title"]}")]);
        }
        return new(products, defender, active ? Threats(m, now) : [], null, m.IsServer, Doubled(m) ? "Beispiel Server Security" : null);
    }

    private static List<AvThreatDto> Threats(DemoMachine m, DateTimeOffset now)
    {
        var user = $@"{m.Authority}\{m.UserAccount}";
        string Down(string file) => $@"C:\Users\{m.UserAccount}\Downloads\{file}";
        return m.Name switch
        {
            "DO-PC-01" => [new("demo-1", "2147700001", "Trojan:Win32/Beispiel.A", 5, now.AddMinutes(-48), "open", [Down("rechnung.exe")], user, @"C:\Windows\explorer.exe", "den Echtzeitschutz", "0x80070020", now.AddMinutes(-47)),
                new("demo-2", "2147700002", "PUA:Win32/Beispielleiste", 1, now.AddDays(-14), "quarantine", [Down("setup-toolbar.exe")], user, @"C:\Program Files\Beispiel Browser\browser.exe", "die Prüfung von Downloads", null, now.AddDays(-14), Origin: "https://downloads.example.com/setup-toolbar.exe"),
                new("demo-3", "2147519003", "Virus:DOS/EICAR_Test_File", 5, now.AddDays(-26), "removed", [@"D:\Test\eicar.com"], user, null, "eine Prüfung von Hand", null, now.AddDays(-26), AvThreatDto.Ignored)],
            "HAN-PC-HALLE" => [new("demo-1", "2147700004", "HackTool:Win32/Beispiel", 4, now.AddHours(-9), "open", [@"E:\Werkzeuge\keytool.exe"], user, null, "das System", null, now.AddHours(-9))],
            "HL-PC-EMPFANG" => [new("demo-2", "2147700006", "PUA:Win32/Beispielpaket", 1, now.AddDays(-40), "gone", [Down("paket.exe")], user, null, "die Prüfung von Downloads", null, now.AddDays(-39)),
                new("demo-1", "2147700005", "Phish:HTML/Beispiel", 4, now.AddDays(-3), "removed", [Down("sendung.html")], user, null, "die Prüfung von Downloads", null, now.AddDays(-3))],
            _ => [],
        };
    }

    /// <summary>Spielt einen Auftrag nach. Was länger dauert, meldet sich über <paramref name="later"/>.</summary>
    /// <returns>Neuer Stand, Ergebnisse und Ausnahmen für die Antwort, dazu die Meldung.</returns>
    public static (AntivirusStateDto State, List<DefenderResultDto>? Results, string Message, bool Ok) After(AntivirusStateDto state, string op, JsonObject data, DateTimeOffset now, Action<TimeSpan, Func<AntivirusStateDto, AntivirusStateDto>> later)
    {
        var d = state.Defender;
        AntivirusStateDto Threat(Func<AvThreatDto, bool> which, string to) => state with { Threats = [.. (state.Threats ?? []).Select(t => which(t) ? t with { State = to, Error = null, ChangedUtc = now } : t)] };
        AntivirusStateDto Live(bool on, DateTimeOffset? until) => state with { Defender = d! with { Values = Changed(d, DefenderSettings.Realtime, on ? "1" : "0"), PausedUntil = until }, Products = [.. state.Products.Select(p => p.Id == AvArea.Defender ? p with { Realtime = on } : p)] };
        string? Of(string key) => data[key]?.ToString();
        AntivirusStateDto Allow(string? how) => state with { Threats = [.. (state.Threats ?? []).Select(t => t.Threat == Of("threat") ? t with { State = t.State == "allowed" ? "quarantine" : t.State, Allow = how } : t)] };
        switch (op)
        {
            case AvArea.Scan or AvArea.Update when state.Scan is { EndedUtc: null }: return (state, null, "Auf diesem Gerät läuft schon eine Prüfung.", false);
            case AvArea.Scan or AvArea.Update:
                var (kind, target) = (op == AvArea.Update ? AvArea.Update : Of("kind") ?? AvArea.Quick, state.Products.FirstOrDefault(p => p.Id == (Of("product") ?? AvArea.Defender)) ?? state.Products[0]);
                later(TimeSpan.FromSeconds(kind == AvArea.Update ? 6 : 40), s => s.Scan is not { EndedUtc: null } run ? s : s with
                {
                    Scan = run with { EndedUtc = DateTimeOffset.UtcNow, Result = kind == AvArea.Update ? "Definitionen aktualisiert." : "Ohne Fund beendet." },
                    Defender = s.Defender is { } x && target.Id == AvArea.Defender ? kind switch { AvArea.Quick => x with { QuickUtc = DateTimeOffset.UtcNow }, AvArea.Full => x with { FullUtc = DateTimeOffset.UtcNow }, _ => x } : s.Defender,
                    Products = [.. s.Products.Select(p => kind == AvArea.Update && p.Id == target.Id ? p with { DefinitionsUtc = DateTimeOffset.UtcNow, Outdated = false } : p)],
                });
                return (state with { Scan = new(target.Name, kind, now, Of("path")) }, null, $"{AvArea.ScanLabel(kind)} läuft", true);
            case AvArea.Cancel: return state.Scan is { EndedUtc: null } running ? (state with { Scan = running with { EndedUtc = now, Result = "Aus Bastion abgebrochen." } }, null, "Prüfung abgebrochen", true) : (state, null, "Es läuft gerade keine Prüfung, die sich abbrechen lässt.", false);
            case AvArea.Pause when d is not null && d.Locks?.ContainsKey(DefenderSettings.Realtime) != true:
                var minutes = data["minutes"]?.GetValue<int>() ?? 60;
                later(TimeSpan.FromMinutes(minutes), s => s.Defender?.PausedUntil is null ? s : s with { Defender = s.Defender with { Values = Changed(s.Defender, DefenderSettings.Realtime, "1"), PausedUntil = null }, Products = [.. s.Products.Select(p => p.Id == AvArea.Defender ? p with { Realtime = true } : p)] });
                return (Live(false, now.AddMinutes(minutes)), null, $"Echtzeitschutz für {AvArea.Span(minutes)} aus", true);
            case AvArea.Pause: return (state, null, "Der Manipulationsschutz von Windows hält den Echtzeitschutz fest.", false);
            case AvArea.Resume when d is not null: return (Live(true, null), null, "Echtzeitschutz ist wieder an", true);
            case AvArea.Remove: return (Threat(t => t.State == "open", "removed"), null, "Offene Funde entfernt", true);
            case AvArea.Restore: return (Threat(t => t.Id == Of("id"), "allowed"), null, "Datei wiederhergestellt", true);
            case AvArea.Allow: return (Allow(AvThreatDto.Listed), null, AvArea.AllowText, true);
            case AvArea.Unallow: return (Allow(null), null, "Nicht mehr zugelassen, Defender meldet diese Schadsoftware wieder.", true);
            case AvArea.Apply when d is not null && data.Deserialize<DefenderApplyOrder>(JsonSerializerOptions.Web) is { } order:
                var (values, exclusions, results) = (d.Values.ToDictionary(), (d.Exclusions ?? []).ToList(), new List<DefenderResultDto>());
                foreach (var (key, value) in order.Values ?? new Dictionary<string, string>())
                {
                    if (DefenderSettings.Find(key) is not { } s || !values.TryGetValue(key, out var was)) { results.Add(new(key, false, "missing")); continue; }
                    var held = d.Locks?.GetValueOrDefault(key);
                    if (DefenderSettings.Same(s, was, value)) results.Add(new(key, true, Had: true));
                    else if (held is "policy" or "intune" || held == "tamper" && DefenderSettings.Weaker(s, was, value)) results.Add(new(key, false, held));
                    else { values[key] = value; results.Add(new(key, true)); }
                }
                foreach (var x in order.Add ?? []) { var key = $"{x.Kind}|{x.Value}"; var had = exclusions.Contains(key, StringComparer.OrdinalIgnoreCase); if (!had) exclusions.Add(key); results.Add(new(key, true, Had: had)); }
                foreach (var x in order.Drop ?? []) { var key = $"{x.Kind}|{x.Value}"; exclusions.RemoveAll(e => e.Equals(key, StringComparison.OrdinalIgnoreCase)); results.Add(new(key, true)); }
                var on = values.GetValueOrDefault(DefenderSettings.Realtime) == "1";
                return (state with { Defender = d with { Values = values, Exclusions = exclusions, PausedUntil = on ? null : d.PausedUntil }, Products = [.. state.Products.Select(p => p.Id == AvArea.Defender ? p with { Realtime = on } : p)] }, results, "Übernommen", true);
            default: return (state, null, "Das geht auf diesem Gerät nicht.", false);
        }
    }
    private static Dictionary<string, string> Changed(DefenderStateDto d, string key, string value) => new(d.Values) { [key] = value };

    private static readonly string[] Kinds = [DefenderExclusions.Path, DefenderExclusions.Extension, DefenderExclusions.Process];
    private static bool ByPolicy(JsonNode? row) => row?["origin"]?.ToString() == "Gruppenrichtlinie";

    /// <summary>Zeilen für die Ausnahmen von Defender, passend zum Stand. Aus <paramref name="before"/> bleiben die aus Gruppenrichtlinien.</summary>
    public static JsonArray Exclusions(AntivirusStateDto state, JsonArray before)
    {
        var rows = new JsonArray();
        foreach (var key in state.Defender?.Exclusions ?? []) { var at = key.IndexOf('|'); rows.Add(DemoAreas.Exclusion(key[..at], key[(at + 1)..])); }
        if (state.Defender is not null) foreach (var r in before.Where(ByPolicy)) rows.Add(r!.DeepClone());
        return rows;
    }
}
