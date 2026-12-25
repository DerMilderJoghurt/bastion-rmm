using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>
/// Ein kleiner Auszug echter, veröffentlichter Schwachstellen (cves.json) zu den Programmen in <see cref="DemoInventory"/>. Die vollen Datenbanken wären für einen
/// kleinen Demo-Server zu groß. Welche Geräte betroffen sind, rechnet Bastion wie sonst selbst aus.
/// </summary>
internal static class DemoVulnerabilities
{
    private static readonly string[] Feeds = ["kev", "nvd", "cve", "msrc", "ubuntu:noble", "epss", "euvd"];

    /// <summary>„Jetzt aktualisieren“ zeigt, wie ein Lauf aussieht. Geladen wird dabei nichts.</summary>
    public static void Play(VulnFeeds feeds, IServiceScopeFactory scopes, TimeProvider time)
    {
        if (feeds.Playing) return;
        feeds.Playing = true;
        string[] keys = ["kev", "euvd:kev", "epss", "ubuntu:noble", .. Enumerable.Range(0, 4).Select(i => "msrc:" + time.GetUtcNow().AddMonths(-i).ToString("yyyy-MMM", System.Globalization.CultureInfo.InvariantCulture)), "cve", "nvd", "euvd:ids", "euvd"];
        feeds.Progress.Begin(keys);
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var key in keys)
                {
                    feeds.Progress.Start(key);
                    await Task.Delay(300, CancellationToken.None);
                    var size = key switch { "cve" => 24, "nvd" or "ubuntu:noble" => 14, _ => 6 };
                    foreach (var read in new[] { false, true })
                    {
                        if (read) feeds.Progress.Read(size); else feeds.Progress.Load(size);
                        for (var i = 0; i < size; i++, feeds.Progress.Add(1)) await Task.Delay(250, CancellationToken.None);
                    }
                    await using (var scope = scopes.CreateAsyncScope())
                    {
                        var now = time.GetUtcNow();
                        var stored = key.StartsWith("euvd", StringComparison.Ordinal) ? "euvd" : key.Split(':')[0] == "msrc" ? "msrc" : key;
                        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().VulnFeeds.Where(f => f.Key == stored).ExecuteUpdateAsync(s => s.SetProperty(f => f.FetchedUtc, now).SetProperty(f => f.TriedUtc, now));
                    }
                    feeds.Progress.Finish(key, true);
                }
            }
            finally { feeds.Progress.End(); feeds.Playing = false; }
        });
    }

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        await using var stream = typeof(DemoVulnerabilities).Assembly.GetManifestResourceStream("demo-cves") ?? throw new InvalidOperationException("cves.json fehlt im Programm.");
        using var data = await JsonDocument.ParseAsync(stream);
        var root = data.RootElement;

        var ids = new Dictionary<string, short>();
        foreach (var (key, i) in Feeds.Select((k, i) => (k, i)))
        {
            ids[key] = (short)(i + 1);
            db.VulnFeeds.Add(new() { Id = ids[key], Key = key, FetchedUtc = w.Now.AddMinutes(-95), TriedUtc = w.Now.AddMinutes(-95) });
        }
        foreach (var c in root.GetProperty("cves").EnumerateArray())
        {
            var published = new DateTimeOffset(c[4].GetDateTime(), TimeSpan.Zero);
            var score = c[1].ValueKind == JsonValueKind.Number ? c[1].GetSingle() : (float?)null;
            db.VulnCves.Add(new() { Id = c[0].GetInt64(), Score = score, Severity = Severities.Of(score), Vector = c[2].GetString(), Description = c[3].GetString(), PublishedUtc = published, ModifiedUtc = published.AddDays(2), Rank = 3 });
        }
        foreach (var r in root.GetProperty("ranges").EnumerateArray())
            db.VulnRanges.Add(new()
            {
                Feed = ids[r[0].GetString()!], Cve = r[1].GetInt64(), Vendor = r[2].GetString()!, Product = r[3].GetString()!, From = r[4].GetString(), FromExclusive = r[5].GetBoolean(),
                To = r[6].GetString(), ToInclusive = r[7].GetBoolean(), Note = r[8].GetString(), Platforms = r[9].GetInt16(),
            });
        foreach (var e in root.GetProperty("exploited").EnumerateArray())
            db.VulnExploited.Add(new() { Cve = e[0].GetInt64(), Added = DateOnly.FromDateTime(e[1].GetDateTime()), Due = e[2].ValueKind == JsonValueKind.String ? DateOnly.FromDateTime(e[2].GetDateTime()) : null, Ransomware = e[3].GetBoolean(), Eu = true });
        // Die echten Werte ändern sich täglich. Hier genügt, dass sie zum Schweregrad passen.
        var exploited = root.GetProperty("exploited").EnumerateArray().Select(e => e[0].GetInt64()).ToHashSet();
        foreach (var c in root.GetProperty("cves").EnumerateArray())
        {
            var id = c[0].GetInt64();
            var spread = id % 97 / 97f;
            var share = exploited.Contains(id) ? 0.28f + 0.66f * spread : (c[1].ValueKind == JsonValueKind.Number ? c[1].GetSingle() : 4f) >= 8.5f ? 0.004f + 0.21f * spread * spread * spread : 0.0004f + 0.03f * spread * spread;
            db.VulnEpss.Add(new() { Cve = id, Score = share, Percentile = Math.Min(0.999f, 0.12f + 0.88f * MathF.Pow(share, 0.16f)) });
        }

        foreach (var m in w.Machines.Where(m => !m.Firewall))
        {
            List<FoundProgramDto> found = [];
            if (m.Windows && m.Index % 6 == 3) found.Add(new("portable", "PuTTY", "0.78", "Simon Tatham", $@"C:\Users\{m.UserAccount}\Desktop\putty.exe"));
            if (m.Windows && m.Index % 8 == 4) found.Add(new("setup", "7-Zip", "24.08", "Igor Pavlov", $@"C:\Users\{m.UserAccount}\Downloads\7z2408-x64.exe", 1, [$@"D:\Ablage\7z2408-x64.exe"]));
            var at = (m.Online ? w.Now : w.Now.AddHours(-m.OfflineHours)).AddHours(-2 - m.Index % 9);
            db.VulnScans.Add(new() { AgentId = m.Id, ScannedUtc = at, CheckedUtc = at, FilesJson = JsonSerializer.Serialize(found, JsonSerializerOptions.Web) });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var folders = services.GetRequiredService<ScanFolders>();
        foreach (var m in w.Machines.Where(m => !m.Firewall))
        {
            await VulnMatcher.CheckAsync(db, folders, m.Id, w.Now, default);
            db.ChangeTracker.Clear();
        }
        // Sonst wäre jede Lücke genau so alt wie die Demo.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE vuln_findings f SET first_seen_utc = least({w.Now}, greatest(c.published_utc + interval '1 day' + (p.id % 9) * interval '7 hours', {w.Now} - interval '80 days' + (p.id % 30) * interval '1 day'))
            FROM vuln_cves c, vuln_programs p WHERE c.id = f.cve AND p.id = f.program_id
            """);
        await db.VulnPrograms.ExecuteUpdateAsync(s => s.SetProperty(p => p.CheckState, VulnCheckDto.Confirmed).SetProperty(p => p.CheckSteps, "Eintrag am Gerät gefunden\nVersion stimmt überein").SetProperty(p => p.CheckedUtc, w.Now.AddHours(-2)));

        // Behoben: was die Geräte schon hinter sich haben.
        var cves = root.GetProperty("ranges").EnumerateArray().Where(r => r[3].GetString() is "chrome" or "firefox").Select(r => (Cve: r[1].GetInt64(), Chrome: r[3].GetString() == "chrome", To: r[6].GetString())).DistinctBy(r => r.Cve).ToList();
        foreach (var m in w.Machines.Where(m => m is { Windows: true, IsServer: false, Behind: 0 }))
            foreach (var (cve, i) in cves.Where(c => c.Chrome || m.Index % 2 == 0).Select((c, i) => (c, i)).Where(x => (x.i + m.Index) % 3 == 0))
            {
                var gone = w.Now.AddDays(-2 - (i * 5 + m.Index) % 50);
                db.VulnHistory.Add(new() { AgentId = m.Id, Cve = cve.Cve, Name = cve.Chrome ? "Google Chrome" : "Mozilla Firefox (x64 de)", Group = cve.Chrome ? "Google Chrome" : "Mozilla Firefox", Version = cve.Chrome ? "156.0.8055.92" : "153.0.2", NewVersion = cve.Chrome ? "159.0.8154.112" : "162.0", Outcome = "updated", FirstSeenUtc = gone.AddDays(-1 - i % 6), GoneUtc = gone });
            }
        // Eine von Hand ausgeblendete, damit auch dieser Reiter etwas zeigt.
        if (await db.VulnFindings.Join(db.VulnPrograms, f => f.ProgramId, p => p.Id, (f, p) => new { f.Cve, p.Group }).OrderBy(x => x.Cve).FirstOrDefaultAsync() is { } first)
            db.VulnHidden.Add(new() { CustomerId = w.Customers[0].Id, Cve = first.Cve, Group = first.Group, Reason = "Funktion ist bei diesem Kunden per Richtlinie abgeschaltet.", CreatedBy = w.Staff[0].Username, CreatedUtc = w.Now.AddDays(-20) });
        await db.SaveChangesAsync();
    }
}
