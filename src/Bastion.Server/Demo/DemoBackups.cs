using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Erfundene Sicherungen (ab 0.102.0): Veeam, Proxmox VE mit Backup Server, Windows Server-Sicherung, Cove, Acronis und der Veeam Agent. Aufbau wie vom Agent.</summary>
internal static class DemoBackups
{
    private const long GB = 1L << 30;
    private const string Columns = "title product kind state tone last mode duration size next plan target note result id type modes running percent begun version about stops locked failed guests store";
    private const string RunColumns = "start title product state tone mode duration size note id processed read sent speed neck target objects log end";

    /// <summary>Ein Auftrag. <paramref name="Marks"/> sind seine letzten Läufe, der neueste zuletzt: o = gut, w = Warnung, b = Fehler, r = läuft gerade.</summary>
    /// <param name="At">Uhrzeit, <paramref name="Every"/> = Tage zwischen zwei Läufen, <paramref name="Since"/> = so viele Tage liegt der letzte zurück.</param>
    private sealed record Plan(string Product, string Version, string Title, string Kind, string Type, string Target, double Size, double At, int Minutes, string Marks)
    {
        public double Every { get; init; } = 1;
        public int Since { get; init; }
        public string Modes { get; init; } = "normal";
        public string Stops { get; init; } = "";
        public string? Locked { get; init; }
        public string? Bad { get; init; }
        public string? Warn { get; init; }
        /// <summary>So steht der Fehler im Protokoll, wenn er dort anders lautet.</summary>
        public string? Line { get; init; }
        public string? Failed { get; init; }
        public string? Guests { get; init; }
        public string? Store { get; init; }
        public string? Id { get; init; }
        public string? About { get; init; }
        public string? Off { get; init; }
        public int Percent { get; init; }
        /// <summary>Maschinen eines Laufs, „!“ davor = daran lag es.</summary>
        public string[] Machines { get; init; } = [];
    }

    /// <summary>Anfang des letzten Laufs: heute um diese Zeit oder, wenn das noch kommt, gestern.</summary>
    private static DateTimeOffset Last(Plan p, DateTimeOffset now)
    {
        if (p.Marks[^1] == 'r') return now.AddMinutes(-p.Minutes * p.Percent / 100.0);
        var local = now.ToLocalTime();
        var at = new DateTimeOffset(local.Date, local.Offset).AddHours(p.At);
        // Ein Lauf, der noch nicht fertig sein kann, war gestern.
        if (at.AddMinutes(p.Minutes) > now) at = at.AddDays(-1);
        return at.AddDays(-p.Since);
    }

    private static string Length(double minutes) => minutes >= 60 ? $"{(int)(minutes / 60)} Std. {(int)minutes % 60} Min." : minutes >= 1 ? $"{(int)minutes} Min." : $"{(int)(minutes * 60)} Sek.";

    public static (JsonArray Jobs, JsonArray Runs)? For(DemoMachine m, DateTimeOffset now)
    {
        var plans = Plans(m).ToList();
        if (plans.Count == 0) return null;
        var (jobs, runs) = (new List<object?[]>(), new List<object?[]>());
        foreach (var p in plans)
        {
            var (last, id) = (Last(p, now), p.Id ?? DemoData.Id("backup:" + m.Name + p.Title).ToString());
            var mine = p.Marks.Reverse().Select((mark, i) => (Mark: mark, Row: Run(p, id, mark, last.AddDays(-i * p.Every), i))).Where(r => r.Mark != 'r').Select(r => r.Row).ToList();
            runs.AddRange(mine);
            var (running, newest) = (p.Marks[^1] == 'r', mine.FirstOrDefault());
            var next = p.Off is null ? (running ? last : last.AddDays(p.Since)).AddDays(p.Every) : (DateTimeOffset?)null;
            while (next < now && m.Online) next = next.Value.AddDays(p.Every);
            jobs.Add([p.Title, p.Product, p.Kind, running ? $"Läuft, {p.Percent} %" : p.Off is null ? newest?[3] : "Ausgeschaltet", running ? "info" : p.Off is null ? newest?[4] : null, newest?[18], newest?[5], newest?[6], newest?[7], next, p.Off, p.Target, newest?[8], newest?[4], id, p.Type, p.Modes,
                running ? 1 : 0, running ? p.Percent : null, running ? last : null, p.Version, p.About, p.Stops, p.Locked, newest?[4] is "bad" ? p.Failed : null, p.Guests, p.Store]);
        }
        return (DemoAreas.Rows(Columns, [.. jobs]), DemoAreas.Rows(RunColumns, [.. runs.OrderByDescending(r => (DateTimeOffset)r[0]!)]));
    }

    private static object?[] Run(Plan p, string id, char mark, DateTimeOffset start, int i)
    {
        var tone = mark switch { 'b' => "bad", 'w' => "warn", _ => "ok" };
        var full = p.Type is "job" or "agent" && i % 7 == 5;
        var note = mark switch { 'b' => p.Bad ?? "Das Ziel ist nicht erreichbar.", 'w' => p.Warn ?? "Auf dem Ziel wird der Platz knapp.", _ => null };
        // Kommt der Lauf nicht zum Ziel, ist er schnell vorbei.
        var minutes = p.Minutes * (mark == 'b' && p.Failed is null && p.Type is not BackupAreas.Verify ? .1 : .9 + i % 4 * .06);
        var size = mark == 'b' && p.Failed is null ? 0 : (long)(p.Size * (full ? 6 : .8 + i % 5 * .1) * GB);
        var end = start.AddMinutes(minutes);
        string At(double part) => start.AddMinutes(minutes * part).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var broken = note is null ? null : mark == 'b' ? $"{At(.5)}  ERROR: {p.Line ?? note}" : $"{At(.5)}  WARN: {note}";
        string Machine(string name, int n)
        {
            var mine = name[0] == '!' && note is not null ? tone : "ok";
            var part = p.Machines.Length == 0 ? 0 : size / p.Machines.Length;
            return string.Join('\t', name.TrimStart('!'), mine, part * 9, part * 2, mine == "bad" ? "" : part, (int)(minutes * 60 / p.Machines.Length * (.7 + n % 3 * .3)), mine == "ok" ? "" : p.Line ?? note);
        }
        // Protokolle hebt Bastion nur für die neuesten Läufe auf.
        var log = i > 9 ? null : string.Join('\n', new[] { $"{At(0)}  {p.Title}: started" }.Concat(p.Machines.SelectMany((x, n) => new[] { $"{At((n + .1) / (p.Machines.Length + 1.0))}  Processing {x.TrimStart('!')}" })).Append(broken).Append($"{At(1)}  finished with {tone switch { "bad" => "status: failed", "warn" => "status: warning", _ => "status: ok" }}").OfType<string>());
        var veeam = p.Product == BackupAreas.VeeamServer;
        var mode = p.Type is "job" or "computer" or "agent" or "files" ? full ? "Voll" : "Inkrementell" : p.Product == BackupAreas.ProxmoxVe ? "Im Betrieb" : null;
        return [start, p.Title, p.Product, tone switch { "bad" => "Fehlgeschlagen", "warn" => "Mit Warnung", _ => "Erfolgreich" }, tone, mode, Length(minutes), size, note, id, veeam ? size * 9 : null, veeam ? size * 2 : null, veeam ? size : null, veeam && size > 0 ? 85L * 1024 * 1024 + i * 1024 * 1024 : null,
            veeam && size > 0 ? "Ziel" : null, p.Target, i > 9 || p.Machines.Length == 0 ? null : string.Join('\n', p.Machines.Select(Machine)), log, end];
    }

    private static IEnumerable<Plan> Plans(DemoMachine m)
    {
        if (m.Has("veeam"))
        {
            const string V = BackupAreas.VeeamServer, N = "13.0.1.1071", Nas = "NAS Serverraum", Both = "normal full", Halt = "soft now";
            yield return new(V, N, "Server täglich", "Sicherung, 6 VMs", "job", Nas, 41, 1, 130, "ooooooooooooooooboooooooowor") { Modes = Both, Stops = Halt, Percent = 64, Machines = ["HAN-DC-01", "!DEMO-SQL-01", "DEMO-APP-01", "DEMO-FILE-01"], Warn = "DEMO-SQL-01, Failed to truncate Microsoft SQL Server transaction logs." };
            yield return new(V, N, "Arbeitsplätze Fertigung", "Veeam Agent, 5 PCs", "computer", Nas, 12, 22, 34, "oooooooooooooooooooooooob")
            {
                Modes = Both, Stops = "now", Machines = ["!HAN-PC-01", "!HAN-PC-02", "!HAN-PC-03", "!HAN-PC-04", "!HAN-PC-HALLE"], Bad = @"Failed to connect to share '\\nas-demo\backup'. The network path was not found.",
            };
            yield return new(V, N, "Kopie ins Lager", "Sicherungskopie", "job", "NAS Braunschweig", 59, 23.5, 125, "ooooooooooowooooooooow") { Stops = "now", Warn = "Repository is running low on free space, only 6% free.", Machines = ["HAN-DC-01", "DEMO-SQL-01", "DEMO-APP-01"] };
            yield return new(V, N, "Freigaben Konstruktion", "Dateisicherung", "files", Nas, 12.4, 20, 38, new string('o', 28)) { Stops = "now" };
            yield return new(V, N, "Monatsband", "Bandsicherung", "tape", "LTO-Laufwerk", 1900, 4, 372, new string('o', 11)) { Every = 30, Since = 9, Stops = "now" };
            yield return new(V, N, "Alte Buchhaltung", "Sicherung, 1 VM", "job", Nas, 2.1, 1, 9, new string('o', 16)) { Modes = Both, Since = 75, Off = "Zeitplan ausgeschaltet", Machines = ["DEMO-BUHA-ALT"] };
        }
        else if (m.Has("proxmox"))
        {
            const string V = BackupAreas.ProxmoxVe, N = "9.1.4";
            var pbs = DemoMachine.All().First(x => x.Has("pbs")).Ip + "|backup-01|";
            yield return new(V, N, "Alle Gäste nachts", "6 Gäste, Snapshot, zstd", "vzdump", "pbs-backup-01", 86, 21, 64, "oooooooooooooooooooooooowob")
            {
                Id = "backup-4f1c2a90-71d3", Stops = "now", Guests = "101,102,103,104,105,106", Store = pbs, Failed = "103\tDO-EX-01 (VM 103)", Bad = "1 von 6 fehlgeschlagen: DO-EX-01, job failed with err -5 - Input/output error", Warn = "DO-WEB-01, guest-fsfreeze-freeze failed - got timeout",
                Line = "Backup of VM 103 failed - job failed with err -5 - Input/output error", Machines = ["DO-DC-01 (VM 101)", "DO-TS-01 (VM 102)", "!DO-EX-01 (VM 103)", "DO-WEB-01 (VM 104)", "DO-DB-01 (CT 105)", "DO-ARCHIV-01 (VM 106)"],
            };
            yield return new(V, N, "Datenbank stündlich", "DO-DB-01, Snapshot, zstd", "vzdump", "pbs-backup-01", 1.1, 0, 13, new string('o', 40) + "r") { Id = "backup-9b70de14-0c55", Every = 1 / 24.0, Percent = 38, Stops = "now", Guests = "105", Store = pbs, Machines = ["DO-DB-01 (CT 105)"] };
            yield return new(V, N, "Wochenende auf USB", "4 Gäste, Stop, zstd", "vzdump", "usb-platte", 612, 8, 160, new string('o', 14)) { Id = "backup-c03e88b7-52aa", Every = 7, Since = 2, Stops = "now", Guests = "101,102,103,104", Machines = ["DO-DC-01 (VM 101)", "DO-TS-01 (VM 102)", "DO-EX-01 (VM 103)", "DO-WEB-01 (VM 104)"] };
        }
        else if (m.Has("pbs"))
        {
            const string V = BackupAreas.ProxmoxBackup, N = "4.2.1", Store = "backup-01", About = "Datenspeicher backup-01, 71 % belegt";
            Plan Task(string title, string kind, string type, double size, double at, int minutes, string marks) => new(V, N, title, kind, type, Store, size, at, minutes, marks) { Id = $"{type}:{Store}", Store = Store, About = About, Stops = "now" };
            Plan Guest(string id, string name, double size, double at, int minutes, string marks) => new(V, N, $"{(id == "105" || id == "210" ? "CT" : "VM")} {id} „{name}“", "Anderer Proxmox VE, nicht in Bastion", BackupAreas.Guest, Store, size, at, minutes, marks)
                { Id = $"guest:{Store}::{(id is "105" or "210" ? "ct" : "vm")}/{id}", Store = Store, About = About, Guests = id, Modes = "", Locked = "Der sendende Proxmox-Server ist nicht in Bastion. Starten geht nur dort." };
            yield return Task("Prüfung wöchentlich", "Prüfen (Verify)", BackupAreas.Verify, 0, 6, 221, "ooooooooooowb") with { Every = 7, Since = 1, Bad = "2 Sicherungen von vm/103 sind beschädigt.", Line = "verify backup-01:vm/103/2026-12-24T20:31:07Z/drive-scsi0.img.fidx failed: chunks could not be verified", Warn = "Ein Lauf wurde unterbrochen." };
            yield return Task("Aufräumen", "Alte Sicherungen entfernen (Prune)", BackupAreas.Prune, 0, .5, 1, new string('o', 24));
            yield return Task("Speicher freigeben", "Garbage Collection", BackupAreas.Collect, 148, 1, 22, new string('o', 20));
            yield return Task("Abgleich nach Hannover", "Abgleich (Sync), Push", BackupAreas.Sync, 80, 23.75, 129, "oooooooooooooooooow") with { Target = "pbs-hannover", Warn = "sync group vm/104 failed - owner check failed (backup@pbs != root@pam)" };
            yield return Guest("101", "DO-DC-01", 6.3, 21, 12, new string('o', 20));
            yield return Guest("102", "DO-TS-01", 22.6, 21.2, 19, new string('o', 20));
            yield return Guest("103", "DO-EX-01", 41, 21.5, 24, "ooooooooooooooooooob") with { Bad = "backup ended but finish flag is not set" };
            yield return Guest("104", "DO-WEB-01", 4.1, 22, 5, new string('o', 20));
            yield return Guest("105", "DO-DB-01", 1.1, 0, 5, new string('o', 40)) with { Every = 1 / 24.0 };
            yield return Guest("106", "DO-ARCHIV-01", 9.8, 22.1, 9, new string('o', 20));
            yield return Guest("210", "zeiterfassung", 3.2, 23, 6, new string('o', 20));
        }
        else if (m.Name == "HB-SRV-01") yield return new(BackupAreas.Windows, "", "Windows-Server-Sicherung", "Dieses Gerät", "wsb", "Sicherungsplatte (E:)", 22, 21, 48, "oooooooooooooooooooow") { Warn = "Ein Laufwerk wurde übersprungen: D: war gesperrt." };
        else if (m.Name == "KS-SRV-01") yield return new(BackupAreas.Windows, "", "Windows-Server-Sicherung", "Dieses Gerät", "wsb", "Sicherungsplatte (E:)", 18, 21, 41, new string('o', 18)) { Since = 4 };
        else if (m.Name == "HL-SRV-01")
            yield return new(BackupAreas.Acronis, "15.0.42210", "Hotelserver", "Ganze Maschine", "acronis", "Acronis-Speicher", 34, 23, 52, "ooooooooooooobbb") { Modes = "", Locked = "Acronis bietet dafür keinen beschriebenen Befehl. Starten geht in der Acronis-Konsole.", Bad = "Authentication failed: the credentials for the backup location have expired." };
        else if (m.Name == "HH-DC-01")
        {
            const string V = BackupAreas.Cove, N = "25.11";
            yield return new(V, N, "Systemstatus", "Cove, Datenquelle", "cove", "Cove-Cloud", .4, .5, 6, "ooooooooooooooooooooo") { Stops = "now" };
            yield return new(V, N, "Dateien und Ordner", "Cove, Datenquelle", "cove", "Cove-Cloud", 2.2, .6, 14, "ooooooooooooowooooooo") { Stops = "now" };
        }
        else if (DemoAreas.VeeamAgent(m) || m.Name == "HAN-SRV-01")
            yield return new(BackupAreas.VeeamAgent, "13.0.1.1071", "Sicherung " + m.Name, "Dieses Gerät", "agent", "NAS", 7, 18, 21, m.Index % 10 == 0 ? "oooooooooooooooobb" : "oooooooooooooooooo") { Modes = "normal full standalone", Stops = "now" };
    }

    // ---------------- Knöpfe ----------------
    private static JsonObject? Find(JsonArray jobs, JsonObject data) => jobs.OfType<JsonObject>().FirstOrDefault(j => j["product"]?.ToString() == data["product"]?.ToString() && j["title"]?.ToString() == data["name"]?.ToString());

    /// <summary>Was gerade läuft. Der Balken rückt mit der Zeit vor, kommt in der Demo aber nie ans Ende.</summary>
    public static BackupProgressList Progress(JsonArray jobs, DateTimeOffset now)
        => new([.. jobs.OfType<JsonObject>().Where(j => j["running"]?.GetValue<int>() == 1).Select(j => new BackupProgress(j["product"]!.ToString(), j["id"]?.ToString(), j["title"]!.ToString(), Percent(j, now)))], false);
    private static int Percent(JsonObject j, DateTimeOffset now)
        => Math.Min(99, (j["percent"]?.GetValue<int>() ?? 0) + (int)((now.ToUnixTimeMilliseconds() - (j["seen"]?.GetValue<long>() ?? now.ToUnixTimeMilliseconds())) / 4000));

    public static bool Start(JsonArray jobs, JsonObject data, DateTimeOffset now)
    {
        if (Find(jobs, data) is not { } job || job["running"]?.GetValue<int>() == 1) return false;
        var at = now.ToUnixTimeMilliseconds();
        (job["running"], job["percent"], job["begun"], job["seen"], job["state"], job["tone"]) = (1, 3, at, at, "Läuft, 3 %", "info");
        return true;
    }
    public static bool Stop(JsonArray jobs, JsonObject data)
    {
        if (Find(jobs, data) is not { } job || job["running"]?.GetValue<int>() != 1) return false;
        foreach (var key in new[] { "percent", "begun", "seen" }) job.Remove(key);
        (job["running"], job["state"], job["tone"], job["result"], job["note"]) = (0, "Fehlgeschlagen", "bad", "bad", "Der Lauf wurde abgebrochen.");
        return true;
    }

    public static BackupPrunePreview Preview(DateTimeOffset now)
        => new(38, 254, 9, 3, false, "die letzten 7 Tage, 4 Wochen und 6 Monate", [.. Enumerable.Range(0, 38).Select(i => $"{(i % 6 == 4 ? "ct" : "vm")}/{101 + i % 6}  {now.AddDays(-9 - i).ToLocalTime().ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture)}")]);
}
