namespace Bastion.Server.ServerRoles.Services;

public static partial class ServiceInsights
{
    private static string Vmware(InsightBuilder i)
    {
        var center = i.Yes("vcenter") == true;
        // ---- Alarme ----
        var open = i.Rows("alarms").Where(a => !InsightBuilder.On(a, "ackKey")).OrderBy(a => InsightBuilder.Text(a, "tone") == "bad" ? 0 : 1).ToList();
        foreach (var a in open.Take(5))
        {
            var (title, text) = (InsightBuilder.Text(a, "title"), string.Join(" · ", new[] { InsightBuilder.Text(a, "target"), InsightBuilder.Text(a, "detail"), InsightBuilder.Time(a, "since") is { } since ? $"Seit {InsightBuilder.At(since)}" : "" }.Where(t => t.Length > 0)));
            if (InsightBuilder.Text(a, "tone") == "bad") i.Bad(title, text, "alarms", InsightBuilder.Text(a, "id")); else i.Warn(title, text, "alarms", InsightBuilder.Text(a, "id"));
        }
        if (open.Count > 5) i.Warn($"{InsightBuilder.N(open.Count - 5)} weitere Alarme stehen an", "Alle stehen unter „Alarme“.", "alarms");

        // ---- Was VMware selbst nicht meldet ----
        var old = i.Rows("snapshots").Where(s => InsightBuilder.Text(s, "tone") == "warn").ToList();
        if (old.Count > 0)
        {
            var bytes = old.Sum(s => InsightBuilder.Number(s, "size") ?? 0);
            i.Warn(old.Count == 1 ? "Ein Snapshot ist älter als zwei Wochen" : $"{InsightBuilder.N(old.Count)} Snapshots sind älter als zwei Wochen",
                $"{InsightBuilder.Names(old.Select(s => InsightBuilder.Text(s, "vm")).Distinct())}{(bytes > 0 ? $" · Sie belegen {InsightBuilder.Bytes(bytes)}" : "")} · Snapshots wachsen und bremsen die VM. Lösche sie, sobald du sie nicht mehr brauchst.", "snapshots");
        }
        if (i.Number("drift") is { } drift && Math.Abs(drift) > 90) i.Warn($"Die Uhr geht {Length(Math.Abs(drift))} {(drift > 0 ? "vor" : "nach")}", center ? "Prüfe den Zeitabgleich im vCenter." : "Trag am Host einen Zeitserver ein und schalte den Dienst „NTP“ ein. VMs übernehmen sonst die falsche Zeit.");
        if (i.Time("licenseEnd") is { } end && end < i.Now.AddDays(30))
            if (end < i.Now) i.Bad(i.Yes("trial") == true ? "Der Testzeitraum ist abgelaufen" : "Die Lizenz ist abgelaufen", "Laufende VMs laufen weiter. Einmal aus, starten sie nicht mehr.");
            else i.Warn(i.Yes("trial") == true ? "Der Testzeitraum läuft bald ab" : "Die Lizenz läuft bald ab", $"Am {InsightBuilder.Day(end)}. Danach startet keine VM mehr, die einmal aus war.");
        foreach (var h in i.Rows("hosts").Where(h => InsightBuilder.Text(h, "sshKey") == "1" && !center)) i.Info("SSH ist eingeschaltet", "Schalte es aus, wenn du es nicht brauchst.", "hosts", InsightBuilder.Text(h, "id"), "host.ssh.off");
        if (i.Yes("free") == true) i.Info("Das ist der kostenlose ESXi", "Er lässt über seine Schnittstelle nur Ansehen zu. Zum Starten, Stoppen und für Snapshots brauchst du seine Weboberfläche.");
        else if (i.Yes("canChange") == false) i.Info("Der Benutzer darf nur ansehen", $"Zum Starten, Stoppen und für Snapshots braucht „{i.Text("login")}“ eine Rolle mit mehr Rechten. Lege am besten eine eigene Rolle „Bastion“ dafür an.");
        if (!center && i.Text("manager") is { Length: > 0 } manager && i.Text("center") is null) i.Info($"Ein vCenter verwaltet diesen Host ({manager})", "Es ist noch nicht in Bastion. Füge es als Netzwerkgerät hinzu, dann siehst du hier seine Alarme und bestätigst sie auch dort.");

        // ---- Zahlen ----
        var (vms, hosts, stores) = (i.Rows("vms"), i.Rows("hosts"), i.Rows("stores"));
        var on = vms.Count(v => InsightBuilder.Text(v, "power") == "on");
        i.Tile("Virtuelle Maschinen", $"{InsightBuilder.N(on)} von {InsightBuilder.N(i.Count("vms"))}", "laufen", table: "vms");
        if (hosts.Count > 0)
        {
            double Sum(string part, string all) => hosts.Sum(h => (InsightBuilder.Number(h, part) ?? 0) * (InsightBuilder.Number(h, all) ?? 0)) / Math.Max(1, hosts.Sum(h => InsightBuilder.Number(h, all) ?? 0));
            var (cpu, memory, cores, ram) = (Sum("cpu", "cores"), Sum("memory", "ram"), hosts.Sum(h => InsightBuilder.Number(h, "cores") ?? 0), hosts.Sum(h => InsightBuilder.Number(h, "ram") ?? 0));
            i.Tile("Prozessor", $"{InsightBuilder.N(Math.Round(cpu))} %", InsightBuilder.N(cores, "1 Kern", "Kerne") + (i.Number("ghz") is { } ghz ? $", {InsightBuilder.N(ghz)} GHz" : ""), InsightBuilder.PercentTone(cpu), center ? "hosts" : "");
            i.Tile("Arbeitsspeicher", $"{InsightBuilder.N(Math.Round(memory))} %", $"von {InsightBuilder.Bytes(ram)}", InsightBuilder.PercentTone(memory), center ? "hosts" : "");
        }
        var (size, free) = (stores.Sum(s => InsightBuilder.Number(s, "size") ?? 0), stores.Sum(s => InsightBuilder.Number(s, "free") ?? 0));
        var full = stores.Max(s => InsightBuilder.Number(s, "used")) ?? 0;
        if (size > 0) i.Tile("Datenspeicher", $"{InsightBuilder.Bytes(free)} frei", $"von {InsightBuilder.Bytes(size)}", InsightBuilder.PercentTone(full), "stores");
        if (center) i.Tile("Hosts", InsightBuilder.N(hosts.Count), hosts.Count(h => InsightBuilder.Text(h, "tone") == "bad") is > 0 and var away ? $"{InsightBuilder.N(away)} nicht erreichbar" : "alle verbunden", hosts.Any(h => InsightBuilder.Text(h, "tone") == "bad") ? "bad" : "", "hosts");
        else if (i.Time("since") is { } up) i.Tile("Läuft seit", InsightBuilder.N(Math.Max(0, -i.DaysTo(up) - 1), "1 Tag", "Tagen"), InsightBuilder.At(up));

        // ---- Karten ----
        i.Card(center ? "vCenter" : "Host",
        [
            InsightBuilder.F("Modell", i.Text("model")), InsightBuilder.F("Prozessor", i.Text("cpuModel")), InsightBuilder.F("Version", i.Text("version") is { } version ? $"{i.Text("product")} {version}{(i.Text("build") is { } build ? $" ({build})" : "")}" : null), InsightBuilder.F("Seriennummer", i.Text("serial"), "mono"), InsightBuilder.F("BIOS", i.Text("bios")),
            InsightBuilder.F("Lizenz", i.Text("license")), InsightBuilder.F(i.Yes("trial") == true ? "Testzeitraum bis" : "Lizenz bis", i.Time("licenseEnd") is { } until ? InsightBuilder.Day(until) : null), InsightBuilder.F("Wartungsmodus", i.Yes("maintenance"), "An", "Aus", "warn"),
            InsightBuilder.F("SSH", i.Text("ssh")), InsightBuilder.F("ESXi-Shell", i.Text("shell")), InsightBuilder.F("Zeitabgleich", i.Text("ntp")), InsightBuilder.F("Nur über das vCenter bedienbar (Lockdown)", i.Yes("lockdown")),
        ]);
        i.Card("Verbindung",
        [
            InsightBuilder.F("Abgefragt über", i.Text("monitor")), InsightBuilder.F("Anmeldung", i.Text("login")), InsightBuilder.F("Rolle", i.Text("role")), InsightBuilder.F("Darf", i.Yes("canChange") is { } may ? may ? "Ansehen und ändern" : "Nur ansehen" : null),
            InsightBuilder.F("Abfrage", i.Number("every") is { } every ? every > 0 ? $"Alle {InsightBuilder.N(every)} Minuten" : "Nur von Hand" : null), InsightBuilder.F("vCenter", i.Text("center") ?? i.Text("manager")), InsightBuilder.F("Zertifikat", i.Text("certificate") is { Length: > 16 } c ? $"{c[..16]} …" : null, "mono"),
        ], "connection");
        return center ? $"{InsightBuilder.N(hosts.Count, "1 Host", "Hosts")}, {InsightBuilder.N(on)} von {InsightBuilder.N(vms.Count)} VMs laufen" : $"{InsightBuilder.N(on)} von {InsightBuilder.N(vms.Count)} VMs laufen";
    }

    private static string Length(double seconds) => seconds < 120 ? $"{InsightBuilder.N(Math.Round(seconds))} Sekunden" : seconds < 7200 ? $"{InsightBuilder.N(Math.Round(seconds / 60))} Minuten" : $"{InsightBuilder.N(Math.Round(seconds / 3600))} Stunden";
}
