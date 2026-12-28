using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

internal static partial class DemoServices
{
    private static string Drive(DemoMachine m) => DemoAreas.Shares(m) is [{ Path: { } path }, ..] ? path[..2] : "D:";

    private static JsonObject Files(DemoMachine m, DateTimeOffset now)
    {
        var drive = Drive(m);
        var spread = m.Name is "HAN-SRV-01" or "BS-SRV-01";
        var size = m.Disk * GB;
        var own = DemoMachine.All().Where(x => x.Site == m.Site && x is { IsServer: false, Windows: true }).ToList();
        string User(DemoMachine x) => $@"{m.Authority}\{x.UserAccount}";
        (string File, string Folder, string Mode)[] names = [("Kalkulation 2027.xlsx", @"Vertrieb", "Bearbeiten"), ("Tourenplan.xlsx", @"Versand", "Lesen"), ("lager.accdb", @"Lager", "Bearbeiten"), ("Angebot 4711.docx", @"Vertrieb", "Bearbeiten"), ("Preisliste.pdf", @"Vertrieb", "Lesen"), ("Halle 2.dwg", @"Technik\Zeichnungen", "Bearbeiten"), ("Urlaub 2027.xlsx", @"Personal", "Lesen")];
        var open = own.Count == 0 ? [] : names.Select((f, i) => { var x = own[i % own.Count]; return new object?[] { $"{9000 + i}", f.File, $@"{drive}\Daten\{f.Folder}", User(x), x.Name, now.AddMinutes(-37 * (i + 1)), f.Mode, $@"{drive}\Daten\{f.Folder}\{f.File}", $"{70 + i % own.Count}", f.Mode == "Lesen" ? null : "info" }; }).ToArray();
        const string volumeId = "{5e000000-0000-4000-8000-000000000001}", systemId = "{5e000000-0000-4000-8000-000000000002}";
        var shadows = m.Site != 3;
        var root = $@"\\{DemoData.DomainOf(m.Site)}\Dateien";
        return State(Facts(("smb1", m.Site == 3), ("signing", m.Site != 3), ("encrypt", false), ("guest", false), ("fsrm", true)),
            ("shares", Rows("id title path rights state users caching description encrypted abe hidden special tone", [.. DemoAreas.Shares(m).Where(s => s.Path is not null && !s.Name.Contains("NETLOGON", StringComparison.Ordinal) && !s.Name.Contains("SYSVOL", StringComparison.Ordinal) && s.Name is not ("ADMIN$" or "C$")).Select(s =>
                { var wide = s.Name == "Scans"; return new object?[] { s.Name, s.Name, s.Path, wide ? "Jeder: Vollzugriff" : $"{m.Authority}\\G_Mitarbeiter: Ändern\n{m.Authority}\\Domänen-Admins: Vollzugriff", wide ? "Jeder darf ändern" : "In Ordnung", wide ? 0 : own.Count, "Auf Wunsch des Benutzers", s.Description, s.Name == "Verwaltung" ? "Ja" : "Nein", wide ? "Nein" : "Ja", s.Hidden ? 1 : 0, 0, wide ? "warn" : "ok" }; })])),
            ("open", Rows("id title folder user device since mode path session tone", open)),
            ("sessions", Rows("id title device files since idle dialect state tone", [.. own.Select((x, i) => new object?[] { $"{70 + i}", User(x), x.Name, open.Count(o => (string?)o[4] == x.Name), now.AddHours(-i - 2), i % 3 == 0 ? "4 Min." : "12 Sek.", m.Site == 3 && i == 0 ? "1.5" : "3.1.1", m.Site == 3 && i == 0 ? "Veraltet (SMB 1)" : "In Ordnung", m.Site == 3 && i == 0 ? "warn" : "ok" })])),
            ("volumes", Rows("id title used free size shadow shadowUsed shadowMax schedule oldest on maxGb times days tone",
                [volumeId, $"{drive} (Daten)", (int)(m.Used * 100), (long)(size * (1 - m.Used)), size, shadows ? "An, 14 vorhanden" : "Aus", shadows ? 124 * GB / 10 : null, shadows ? 20 * GB : null, shadows ? "Montag bis Freitag, 07:00 und 12:00" : null, shadows ? now.AddDays(-14) : null, shadows ? 1 : 0, shadows ? 20 : null, shadows ? "07:00, 12:00" : null, "week", m.Used >= .9 ? "bad" : m.Used >= .8 ? "warn" : null],
                [systemId, "C: (System)", 41, 71 * GB, 120 * GB, "Aus", null, null, null, null, 0, null, null, "week", null])),
            ("shadows", shadows ? Rows("id title volume origin visible", [.. Enumerable.Range(0, 14).Select(i => new object?[] { $"{{5e000000-0000-4000-8000-0000000001{i:00}}}", new DateTimeOffset(now.Date.AddDays(-1 - i / 2).AddHours(i % 2 == 0 ? 12 : 7), TimeSpan.Zero), drive, "Schattenkopien für Benutzer", "Ja" })]) : new JsonArray()),
            ("quotas", Rows("id title used usedBytes limit kind warn kindKey limitGb tone", [$@"{drive}\Profile\clara.probe", $@"{drive}\Profile\clara.probe", 96, 96 * GB / 10, 10 * GB, "Hart", 85, "hard", 10, "bad"], [$@"{drive}\Scans", $@"{drive}\Scans", 76, 38 * GB, 50 * GB, "Weich", 85, "soft", 50, "ok"])),
            ("dfsn", !spread ? new JsonArray() : Rows("id title targets state root description type tone", [root, root, $@"\\{m.Name}\Dateien", "Erreichbar", root, null, "root", "ok"], [root + @"\Daten", root + @"\Daten", "\\\\HAN-SRV-01\\Daten\n\\\\BS-SRV-01\\Daten", "Erreichbar", root, "Gemeinsame Ablage", "folder", "ok"], [root + @"\Archiv", root + @"\Archiv", @"\\HAN-ALT-01\Archiv", "Nicht erreichbar", root, null, "folder", "bad"])),
            ("dfstargets", !spread ? new JsonArray() : Rows("id title path state priority on folder tone", [root + @"\Daten|\\HAN-SRV-01\Daten", @"\\HAN-SRV-01\Daten", root + @"\Daten", "Erreichbar", "Nach Standort", 1, root + @"\Daten", "ok"], [root + @"\Daten|\\BS-SRV-01\Daten", @"\\BS-SRV-01\Daten", root + @"\Daten", "Erreichbar", "Nach Standort", 1, root + @"\Daten", "ok"], [root + @"\Archiv|\\HAN-ALT-01\Archiv", @"\\HAN-ALT-01\Archiv", root + @"\Archiv", "Nicht erreichbar", "Nach Standort", 1, root + @"\Archiv", "bad"])),
            ("dfsr", !spread ? new JsonArray() : Rows("id title group path partners backlog state staging conflicts last folderId groupId volume paused stagingMb tone",
                ["5e000000-0000-4000-8000-00000000d001", "Daten", "Standorte", $@"{drive}\Daten", m.Name == "HAN-SRV-01" ? "BS-SRV-01" : "HAN-SRV-01", m.Name == "HAN-SRV-01" ? 1284 : 0, m.Name == "HAN-SRV-01" ? "Läuft" : "Angehalten", m.Name == "HAN-SRV-01" ? 91 : 12, 34 * MB, now.AddDays(-2), "5e000000-0000-4000-8000-00000000d001", "5e000000-0000-4000-8000-00000000d0ff", volumeId, m.Name == "HAN-SRV-01" ? 0 : 1, 4096, m.Name == "HAN-SRV-01" ? "ok" : "bad"],
                ["5e000000-0000-4000-8000-00000000d002", "Verwaltung", "Standorte", $@"{drive}\Verwaltung", m.Name == "HAN-SRV-01" ? "BS-SRV-01" : "HAN-SRV-01", 6, "Läuft", 8, 0, now.AddMinutes(-4), "5e000000-0000-4000-8000-00000000d002", "5e000000-0000-4000-8000-00000000d0ff", volumeId, 0, 4096, "ok"])),
            ("services", Running([("LanmanServer", "Server (Freigaben)", true), .. spread ? [("DFSR", "DFS-Replikation", true), ("Dfs", "DFS-Namespace", true)] : Array.Empty<(string, string, bool)>(), ("SrmSvc", "Ressourcen-Manager für Dateiserver", true)])));
    }

    private static JsonObject Print(DemoMachine m, DateTimeOffset now)
    {
        var net = m.Ip[..m.Ip.LastIndexOf('.')];
        string[] users = [.. DemoMachine.All().Where(x => x.Site == m.Site && !x.IsServer).Select(x => x.UserAccount)];
        string[] docs = ["Lieferscheine.pdf", "Rechnung 20261204", "Tourenplan.xlsx", "Angebot 4711.docx", "Inventurliste", "Lieferschein 8821", "Urlaubsantrag.pdf", "Wochenplan"];
        var jobs = docs.Select((d, i) => new object?[] { $"Büro 1. OG|{40 + i}", d, "Büro 1. OG", users[i % users.Length], i == 0 ? 24 : 1 + i % 4, i == 0 ? 48 * MB : (300 + 90 * i) * 1024L, now.AddMinutes(-184 + 9 * i), i == 0 ? "Hängt" : "Wartet", i + 1, $"PC-{i + 1:00}", 0, i == 0 ? "bad" : null }).ToList();
        for (var i = 0; i < 2; i++) jobs.Add([$"Etiketten Versand|{60 + i}", "Versandetikett", "Etiketten Versand", users[0], 1, 12 * 1024L, now.AddMinutes(-31 + i), i == 0 ? "Kein Papier" : "Wartet", i + 1, "PC-01", 0, i == 0 ? "warn" : null]);
        return State(Facts(("adminDrivers", true), ("remote", true), ("spool", @"C:\Windows\System32\spool\PRINTERS"), ("spoolBytes", 212 * MB), ("log", true), ("pagesToday", 184)),
            ("printers", Rows("id title place state jobs share address driver port comment paused shared tone",
                ["Büro 1. OG", "Büro 1. OG", "Multifunktionsgerät, Flur", "Auftrag hängt", 8, "Buero-OG", $"{net}.20", "Universal PCL6", $"IP_{net}.20", null, 0, 1, "bad"], ["Etiketten Versand", "Etiketten Versand", "Halle 2", "Kein Papier", 2, "Etiketten", $"{net}.24", "Etikettendrucker 4 Zoll", $"IP_{net}.24", null, 0, 1, "warn"],
                ["Empfang", "Empfang", "Erdgeschoss", "Bereit", 0, "Empfang", $"{net}.21", "Universal PCL6", $"IP_{net}.21", null, 0, 1, "ok"], ["Geschäftsleitung", "Geschäftsleitung", "Farbe, 2. OG", "Angehalten", 0, null, $"{net}.22", "Universal PS", $"IP_{net}.22", "Nur für die Geschäftsleitung", 1, 0, null])),
            ("jobs", Rows("id title printer user pages size at state place device paused tone", [.. jobs])),
            ("drivers", Rows("id title maker version kind used state environment tone", ["Universal PCL6|Windows x64", "Universal PCL6", "Beispiel Druck", "7.2.1.5", "Typ 3", 2, "Benutzt", "Windows x64", "ok"], ["Universal PS|Windows x64", "Universal PS", "Beispiel Druck", "7.2.1.5", "Typ 3", 1, "Benutzt", "Windows x64", "ok"], ["Etikettendrucker 4 Zoll|Windows x64", "Etikettendrucker 4 Zoll", "Muster Etiketten", "5.1.17.0", "Typ 3", 1, "Benutzt", "Windows x64", "ok"], ["Tintendrucker 2014|Windows x64", "Tintendrucker 2014", "Beispiel Druck", "1.0.3.0", "Typ 3", 0, "Unbenutzt", "Windows x64", "warn"])),
            ("ports", Rows("id title address kind printers state deletable tone", [.. new[] { ("20", "Büro 1. OG"), ("21", "Empfang"), ("22", "Geschäftsleitung"), ("24", "Etiketten Versand"), ("29", "") }.Select(p => new object?[] { $"IP_{net}.{p.Item1}", $"IP_{net}.{p.Item1}", $"{net}.{p.Item1}", "Netzwerk", p.Item2, p.Item2.Length > 0 ? "Benutzt" : "Unbenutzt", p.Item2.Length > 0 ? 0 : 1, p.Item2.Length > 0 ? "ok" : null })])),
            ("services", Running(("Spooler", "Druckwarteschlange", true))));
    }

    private static JsonObject Rds(DemoMachine m, DateTimeOffset now)
    {
        string[][] programs = [["Excel", "Outlook", "Warenwirtschaft"], ["Microsoft Edge"], ["Outlook", "Warenwirtschaft"], ["Excel", "Word"]];
        var sessions = Enumerable.Range(0, 9).Select(i =>
        {
            var (f, l) = DemoMachine.Person(i * 3 + 1);
            var user = $@"{m.Authority}\{DemoMachine.Account(f, l)}";
            var away = i % 4 == 3;
            return new object?[] { $"{i + 2}|{user}", user, away ? "Getrennt" : "Aktiv", now.AddHours(-1 - i), away ? "1 Std. 30 Min." : i % 3 == 0 ? "Keiner" : "4 Min.", away ? null : $"DO-TC-{i + 1:00}", away ? 0 : 1 + i * 5 % 11, (22 + i * 7 % 31) * GB / 10, string.Join('\n', programs[i % programs.Length]), i + 2, away ? "disconnected" : "active", away ? 5400 : 60, away ? "warn" : "ok" };
        }).ToArray();
        var profiles = sessions.Select((s, i) => new object?[] { $@"\\DO-ARCHIV-01\Profile\{i}\Profile_{((string)s[1]!).Split('\\')[1]}.vhdx", s[1], "Profildatenträger (FSLogix)", (i == 1 ? 264 : 60 + i * 13) * GB / 10, i == 1 ? 88 : 20 + i * 4, null, "In Benutzung", $@"\\DO-ARCHIV-01\Profile\{i}\Profile_{((string)s[1]!).Split('\\')[1]}.vhdx", 1, 1, null, "info" }).ToList();
        profiles.Add([@"\\DO-ARCHIV-01\Profile\alt\Profile_alt.mitarbeiter.vhdx", "alt.mitarbeiter", "Profildatenträger (FSLogix)", 92 * GB / 10, 31, now.AddDays(-292), "Konto gelöscht", @"\\DO-ARCHIV-01\Profile\alt\Profile_alt.mitarbeiter.vhdx", 0, 1, null, "warn"]);
        profiles.Add([DemoAreas.Sid(m, 0), $@"{m.Name}\Administrator", "Auf diesem Server", 3 * GB, null, now.AddDays(-9), "Nicht angemeldet", @"C:\Users\Administrator", 0, 0, null, "ok"]);
        return State(Facts(("drain", "open"), ("licenseMode", 5), ("licensePolicy", false), ("grace", 12), ("active", 0), ("disconnected", 0), ("idle", 120), ("drives", true), ("clipboard", true), ("memory", m.Ram * GB), ("memoryFree", m.Ram * GB * 22 / 100), ("cpu", 34), ("certUntil", now.AddDays(41)), ("certName", $"CN={m.Name.ToLowerInvariant()}.{DemoData.DomainOf(m.Site)}"), ("broker", $"{m.Name.ToLowerInvariant()}.{DemoData.DomainOf(m.Site)}")),
            ("sessions", Rows("id title state since idle device cpu memory programs session stateKey idleSeconds tone", sessions)),
            ("collections", Rows("id title kind hosts groups description", ["Büro", "Büro", "RemoteApps", m.Name, $@"{m.Authority}\G_Mitarbeiter", "Alle Arbeitsplätze"])),
            ("apps", Rows("id title path collection groups web alias shown tone", ["Büro|wawi", "Warenwirtschaft", @"C:\WaWi\wawi.exe", "Büro", $"{m.Authority}\\G_Lager\n{m.Authority}\\G_Vertrieb", "Sichtbar", "wawi", 1, "ok"], ["Büro|EXCEL", "Excel", @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE", "Büro", $@"{m.Authority}\G_Mitarbeiter", "Sichtbar", "EXCEL", 1, "ok"])),
            ("profiles", Rows("id title kind size used last state path inUse disk locked tone", [.. profiles])),
            ("services", Running(("TermService", "Remotedesktopdienste", true), ("Tssdis", "Verbindungsbroker", true), ("frxsvc", "FSLogix", true))));
    }
}
