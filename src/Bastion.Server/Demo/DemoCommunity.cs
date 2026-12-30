using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Community;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Community der Demo (ab 0.111.0): erfundene Einträge, Wünsche und eine eigene Sammlung. Zu GitHub geht nichts, übernehmen und teilen ist gesperrt.</summary>
internal static class DemoCommunity
{
    private sealed record Sample(string Kind, string Name, string Text, string Author, string Vendor, string[] Systems, string[] Tags, int Up, int Works, int Version, int Age, string News, string Content, (string Kind, string Name, string Content)[]? Parts = null, bool Own = false);

    private static readonly CommunityCategories Sorts = new(
    [
        new("backup", "Backup", "Backup", ["Sicherung"], ["backup", "sicherung", "restore"]), new("services", "Dienste", "Services", [], ["dienst", "get-service", "systemctl"]), new("network", "Netzwerk", "Network", [], ["netzwerk", "ping", "dns"]),
        new("storage", "Speicher und Laufwerke", "Storage and drives", [], ["speicher", "laufwerk", "get-volume", "platte"]), new("security", "Sicherheit", "Security", [], ["sicherheit", "firewall", "defender"]), new("drucker", "Drucker"),
    ]);
    private static readonly Sample[] All =
    [
        new("script", "Freien Speicher prüfen", "Meldet Laufwerke unter der Grenze und zeigt, wie voll alle sind.", "beispieladmin", "Microsoft", ["windows"], ["speicher", "server"], 41, 17, 3, 27, "USB-Laufwerke zählen nicht mehr mit.",
            """{"category":"Server und Dienste","checks":true,"jobs":true,"definition":{"shell":"powershell","script":"param([int]$Grenze = 10)\n\nGet-Volume | Where-Object DriveType -eq 'Fixed' |\n  Where-Object { $_.SizeRemaining / 1GB -lt $Grenze }"}}"""),
        new("workflow", "Neuer PC bekommt alles", "Wartet auf das erste Inventar, setzt den Tag und startet die Einrichtung.", "muster-it", "", ["windows"], ["einrichtung"], 28, 9, 2, 20, "Der Tag steht jetzt vor dem Job.",
            """{"kind":"workflow","definition":{"triggers":[{"kind":"device.new"}],"steps":[{"kind":"tag.add","with":{"tag":"neu"}},{"kind":"job.run","with":{"job":"@job:Grundausstattung"}}]}}""", [("job", "Grundausstattung", """{"kind":"Winget","packages":["Mozilla.Firefox","7zip.7zip"]}""")]),
        new("snmp", "Drucker, Toner und Papier", "Füllstand je Farbe, Papierfächer und Fehler nach der allgemeinen Drucker-MIB.", "druckfuchs", "Beispiel", ["snmp"], ["drucker"], 33, 21, 1, 12, "", """{"category":"Drucker","items":[{"name":"Toner","start":"1.3.6.1.2.1.43.11.1.1.9","unit":"%","ok":"25","warn":"10"}]}"""),
        new("checkpackage", "Grundschutz Windows-Server", "Speicher, Dienste, Ereignisse, Updates und Virenschutz mit bewährten Grenzen.", "muster-it", "Microsoft", ["windows"], ["server", "grundschutz"], 52, 34, 5, 40, "Neuer Check für ausstehende Neustarts.", """{"checks":[{"type":"disk","name":"Speicherplatz","warn":15,"bad":5},{"type":"services","name":"Automatische Dienste"},{"type":"reboot","name":"Neustart ausstehend"}]}"""),
        new("opnsense", "VLAN für Gäste", "Eigenes Netz für Gäste mit Regeln, ohne Zugriff auf das interne Netz.", "netzwerkerin", "OPNsense", ["opnsense"], ["vlan", "gäste"], 19, 6, 1, 9, "", """{"area":"interfaces","values":{"vlan":"50","description":"Gäste","address":"192.0.2.1"}}"""),
        new("job", "Wöchentlich aufräumen", "Leert Temp-Ordner und Papierkorb am Wochenende.", "beispieladmin", "", ["windows"], ["aufräumen"], 14, 8, 2, 6, "Läuft nur noch, wenn niemand angemeldet ist.", """{"kind":"Script","schedule":{"days":["Sunday"],"time":"03:00"},"script":"@script:Temporäre Dateien aufräumen"}""", [("script", "Temporäre Dateien aufräumen", """{"definition":{"shell":"powershell","script":"Remove-Item \"$env:TEMP\\*\" -Recurse -Force -ErrorAction SilentlyContinue"}}""")]),
        new("message", "Neustart heute Abend", "Freundlicher Hinweis auf einen geplanten Neustart.", "tuxhelfer", "", [], ["benutzer"], 11, 0, 1, 4, "", """{"title":"Neustart heute Abend","text":"Dein PC startet heute um 20 Uhr neu. Bitte speichere vorher deine Arbeit."}"""),
        new("bundle", "Praxis-Paket für kleine Büros", "Skripte, Checks und ein Workflow, die zusammen den Alltag abdecken.", "muster-it", "", ["windows"], ["paket"], 23, 12, 1, 2, "", "{}", [("script", "BitLocker-Status prüfen", """{"definition":{"shell":"powershell","script":"Get-BitLockerVolume | Where-Object ProtectionStatus -ne 'On'"}}"""), ("checkpackage", "Büro-PC", """{"checks":[{"type":"disk","name":"Speicherplatz"},{"type":"antivirus","name":"Virenschutz"}]}""")]),
        new("script", "Kassen-Dienst prüfen", "Prüft den Dienst unserer Kassensoftware.", "", "", ["windows"], ["intern"], 0, 0, 0, 15, "", """{"definition":{"shell":"powershell","script":"Get-Service -Name 'Kasse*' | Where-Object Status -ne 'Running'"}}""", Own: true),
    ];

    private static Guid IdOf(Sample s) => DemoData.Id($"community:{s.Kind}:{s.Name}");
    private static ShareEntry Entry(Sample s) => new(ShareEntry.FormatName, ShareEntry.SchemaNow, IdOf(s), s.Kind, s.Name, s.Text, s.Vendor, s.Systems, s.Tags, s.News, "0.111.0", JsonNode.Parse(s.Content)!.AsObject(),
        [.. (s.Parts ?? []).Select(p => new SharePart(DemoData.Id($"community:part:{p.Name}"), p.Kind, p.Name, "", JsonNode.Parse(p.Content)!.AsObject()))], s.Version);

    /// <summary>Ersetzt in der Demo den Abruf bei GitHub.</summary>
    public static ShareEntry? File(Guid id) => All.FirstOrDefault(s => IdOf(s) == id) is { } s ? Entry(s) : null;

    public static async Task CreateAsync(BastionDbContext db, DemoData.World w)
    {
        CommunityItem Item(Sample s, int issue)
        {
            var (entry, author) = (Entry(s), 1000 + s.Author.Length * 37L);
            var hash = ShareEntry.HashOf(entry.Write());
            return new(s.Own ? $"dienste/{s.Name}.bastion.json" : $"{author}/{entry.Id}", entry.Id, s.Kind, s.Name, s.Text, s.Vendor, s.Systems, s.Tags, s.Author, author, s.Version, hash, "0.111.0", s.News, s.Own ? 0 : issue, w.Now.AddDays(-s.Age - 14), w.Now.AddDays(-s.Age), s.Up,
                s.Works == 0 ? [] : [new("Windows 11", "0.111.0", (s.Works + 1) / 2), new("Windows Server 2022", "0.111.0", s.Works / 2)], [.. Enumerable.Range(1, s.Version).Reverse().Select(n => new CommunityVersion(n, w.Now.AddDays(-s.Age - (s.Version - n) * 5), n == s.Version ? s.News : n == 1 ? "" : "Kleine Verbesserungen.", hash, "0.111.0"))], [.. entry.Parts.Select(p => p.Kind)],
                Category: Sorts.Guess(s.Name, s.Text, s.Tags, CommunityCategories.TextOf(entry.Content)),
                Pinned: s.Name is "Grundschutz Windows-Server" or "Praxis-Paket für kleine Büros", Checked: s.Name is "Grundschutz Windows-Server" or "Freien Speicher prüfen" or "Drucker, Toner und Papier" ? w.Now.AddDays(-Math.Min(s.Age, 2)).ToString("O") : "");
        }
        db.Settings.Add(new() { Key = CommunityCategories.Key, Value = Sorts.Write() });
        var main = await db.CommunitySources.FirstAsync(s => s.Main);
        (main.EntriesJson, main.CheckedUtc, main.Commit) = (CommunityLists.Write(All.Where(s => !s.Own).Select((s, i) => Item(s, 20 + i * 3))), w.Now.AddHours(-4), "c07be51d3f");
        main.WishesJson = CommunityLists.Write<CommunityWish>(
        [
            new(61, CommunityWish.Wish, "Drucker auf mehreren Geräten auf einmal einrichten", "Schön wäre ein Job, der einen Netzwerkdrucker samt Treiber auf alle markierten Geräte bringt.", "planned", 18, "druckfuchs", w.Now.AddDays(-19), "", "0.111.0"),
            new(64, CommunityWish.Bug, "Suche findet Umlaute nur in genauer Schreibweise", "Die Suche nach „muller“ findet „Müller“ nicht.", "done", 7, "muster-it", w.Now.AddDays(-13), "Windows Server 2022", "0.110.0"),
            new(70, CommunityWish.Wish, "Bericht als PDF an den Kunden", "Einmal im Monat eine Übersicht mit Updates, Checks und Alarmen.", "open", 24, "muster-it", w.Now.AddDays(-8), "", "0.111.0"),
        ]);
        // Zwei Wünsche kamen von hier, einer hat neue Antworten.
        const long Me = 990_001, Team = 990_002, Other = 990_003;
        db.GitHubAccounts.Add(new() { Id = Guid.CreateVersion7(), GitHubId = Me, Login = "muster-it", ConnectedUtc = w.Now.AddDays(-20), ConnectedBy = w.Admin.Username });
        foreach (var issue in new[] { 64, 70 }) db.CommunityVotes.Add(new() { Id = Guid.CreateVersion7(), Issue = issue, GitHubId = Me, Kind = CommunityVoteEntity.Wish, AtUtc = w.Now.AddDays(-13), By = w.Admin.Username });
        foreach (var (issue, state, lines) in new (int, string, List<TalkLine>)[]
        {
            (61, CommunityTalk.Planned, [new(1, "bastion-team", Team, "Gute Idee, das kommt mit einer der nächsten Versionen.", w.Now.AddDays(-15), true), new(0, "bastion-team", Team, "", w.Now.AddDays(-15).AddMinutes(4), true, CommunityTalk.Planned)]),
            (64, CommunityTalk.Done, [new(2, "bastion-team", Team, "Danke, das ist ein Fehler. Die nächste Version behebt ihn.", w.Now.AddDays(-12), true), new(3, "muster-it", Me, "Super, ich probiere es dann aus.", w.Now.AddDays(-11), false), new(0, "bastion-team", Team, "", w.Now.AddDays(-5), true, CommunityTalk.Done)]),
            (70, CommunityTalk.Open, [new(4, "druckfuchs", Other, "Das könnten wir auch gebrauchen, am liebsten mit eigenem Logo.", w.Now.AddDays(-2), false), new(5, "bastion-team", Team, "Welche Angaben sollen auf die erste Seite?", w.Now.AddHours(-5), true)]),
        })
        {
            var wish = CommunityLists.Wishes(main.WishesJson).First(x => x.Issue == issue);
            db.CommunityTalks.Add(new() { Issue = issue, CheckedUtc = w.Now, LastUtc = lines[^1].At, Json = JsonSerializer.Serialize(new CommunityTalk(issue, wish.Kind, wish.Title, wish.Text, state, wish.Author, issue == 61 ? Other : Me, wish.Created!.Value, lines), JsonSerializerOptions.Web) });
        }
        db.CommunityReads.Add(new() { UserId = w.Admin.Id, Issue = 64, AtUtc = w.Now.AddDays(-5) });
        db.CommunitySources.Add(new() { Id = Guid.CreateVersion7(), Name = "Unsere Sammlung", Repository = "beispiel-it/bastion-sammlung", CreatedUtc = w.Now.AddDays(-15), CreatedBy = w.Admin.Username, CheckedUtc = w.Now.AddHours(-4), Commit = "4f1c9ab27e", EntriesJson = CommunityLists.Write(All.Where(s => s.Own).Select(s => Item(s, 0))) });
        await db.SaveChangesAsync();
    }
}
