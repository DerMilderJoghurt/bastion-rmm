using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Baselines;
using Bastion.Server.Blocks;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Fertige Aktionen, Vorgaben, Wellen und Feiertage (ab 0.113.0).</summary>
public class BlockTests
{
    [Fact]
    public void Jede_Aktion_hat_Skripte_fuer_ihre_Systeme_und_ein_bekanntes_Recht()
    {
        Assert.Equal(BlockCatalog.All.Count, BlockCatalog.All.Select(b => b.Id).Distinct().Count());
        Assert.All(BlockCatalog.All, b =>
        {
            Assert.Contains(Permissions.All, p => p.Key == b.Right);
            foreach (var os in b.Platforms) Assert.False(string.IsNullOrWhiteSpace(b.Script.Definition!.For(os).Script), $"{b.Key} {os}");
            // Was sich als Vorgabe verteilen lässt, muss nachsehen können, ohne etwas zu ändern.
            if (b.Holds) Assert.Contains(BlockModes.Check, b.Modes);
            Assert.Equal(b.Inputs.Count, b.Inputs.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        });
    }

    [Theory]
    [InlineData("wifi", """{"sicherheit":"WPA2","schluessel":"kurz"}""", false)]
    [InlineData("wifi", """{"sicherheit":"Offen"}""", true)]
    [InlineData("certs", """{"zertifikate":"-----BEGIN PRIVATE KEY-----"}""", false)]
    [InlineData("certs", """{"zertifikate":"-----BEGIN CERTIFICATE-----\nAA\n-----END CERTIFICATE-----"}""", true)]
    [InlineData("cleanup", """{"alteProfile":"true","profilTage":"7"}""", false)]
    [InlineData("cleanup", """{"alteProfile":"true","profilTage":"90"}""", true)]
    [InlineData("isolate", """{"minuten":"1"}""", false)]
    [InlineData("rename", "{}", false)]
    [InlineData("browser", """{"startseite":"firma.example"}""", false)]
    [InlineData("browser", """{"startseite":"https://firma.example","edgeErweiterungen":"odfafepnkmbhccpbejgmiehpchacaeak"}""", true)]
    [InlineData("windows", """{"sperreNach":"2000"}""", false)]
    public void Falsche_Angaben_fallen_vor_dem_Speichern_auf(string key, string values, bool good)
        => Assert.Equal(good, BlockCatalog.Find(key)!.Check!(JsonSerializer.Deserialize<Dictionary<string, string>>(values)!) is null);

    // ---- Vorgaben ----
    private static BaselineEntity Baseline(string block, string name) => new() { Id = Guid.NewGuid(), Name = name, Block = block };
    private static AssignmentTarget Target() => default!;

    [Fact]
    public void Je_Art_gilt_die_staerkste_was_sich_ergaenzt_gilt_zusammen()
    {
        BaselineEntity strong = Baseline("windows", "stark"), weak = Baseline("windows", "schwach"), a = Baseline("drives", "P"), b = Baseline("drives", "T");
        var hits = BaselineBook.Rank([(strong, Target()), (a, Target()), (weak, Target()), (b, Target()), (strong, Target())], "windows");
        Assert.Equal(4, hits.Count);
        Assert.Equal("stark", hits.Single(h => h.Baseline == weak).By?.Name);
        Assert.All(hits.Where(h => h.Baseline != weak), h => Assert.Null(h.By));
        // Auf Linux gibt es beides nicht.
        Assert.Empty(BaselineBook.Rank([(strong, Target()), (a, Target())], "linux"));
    }

    [Fact]
    public void Nach_einer_Aenderung_sieht_Bastion_sofort_nach_nach_einem_Fehler_erst_spaeter()
    {
        var now = DateTimeOffset.UtcNow;
        var b = Baseline("windows", "x");
        BaselineStateEntity State(string state, TimeSpan ago, int revision = 1, string level = BaselineEntity.Report) => new() { State = state, CheckedUtc = now - ago, TriedUtc = now - ago, Revision = revision, Level = level };
        Assert.True(BaselineService.Due(new(), b, now));
        Assert.False(BaselineService.Due(State("ok", TimeSpan.FromHours(3)), b, now));
        Assert.True(BaselineService.Due(State("ok", TimeSpan.FromHours(5)), b, now));
        Assert.True(BaselineService.Due(State("ok", TimeSpan.FromMinutes(1), revision: 0), b, now));
        Assert.True(BaselineService.Due(State("ok", TimeSpan.FromMinutes(1), level: BaselineEntity.Enforce), b, now));
        Assert.False(BaselineService.Due(State("failed", TimeSpan.FromMinutes(30)), b, now));
        Assert.True(BaselineService.Due(State("failed", TimeSpan.FromMinutes(61)), b, now));
    }

    [Fact]
    public void Zeilen_aus_dem_Ergebnis_vertragen_Unsinn()
    {
        using var doc = JsonDocument.Parse("""{"rows":[{"name":"A","state":"diff","text":"x"},{"name":"B","state":"info"},5,{"state":"ok"}]}""");
        Assert.Equal(["diff", "ok", "ok"], BaselineService.Rows(doc.RootElement).Select(r => r.State));
        Assert.Empty(BaselineService.Rows((JsonElement?)null));
    }

    // ---- Wellen ----
    private static JobRunEntity Run(string state, DateTimeOffset at) => new() { AgentId = Guid.NewGuid(), State = state, CreatedUtc = at, FinishedUtc = state is JobRunEntity.Running or JobRunEntity.Waiting ? null : at };

    [Fact]
    public void Wellen_teilen_erst_wenige_dann_einen_Teil_dann_den_Rest()
    {
        var all = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToList();
        var split = new JobWaves { First = 5, Percent = 10 }.Split(all, _ => true);
        Assert.Equal([5, 10, 85], split.Values.GroupBy(w => w).OrderBy(g => g.Key).Select(g => g.Count()));
        var pilots = new JobWaves { Devices = [all[7], Guid.NewGuid()], Percent = 0 }.Split(all, _ => true);
        Assert.Equal(1, pilots[all[7]]);
        Assert.Equal(99, pilots.Values.Count(w => w == 3));
    }

    [Fact]
    public void Zu_viele_Fehler_halten_an_und_die_Pause_zaehlt_ab_dem_letzten_Lauf()
    {
        var now = DateTimeOffset.UtcNow;
        var waves = new JobWaves { Pause = 60, Stop = 20 };
        Assert.NotNull(waves.Judge([Run(JobRunEntity.Ok, now), Run(JobRunEntity.Ok, now), Run(JobRunEntity.Failed, now), Run(JobRunEntity.Ok, now)], _ => true, now).Halt);
        Assert.Equal((false, null), waves.Judge([.. Enumerable.Range(0, 5).Select(_ => Run(JobRunEntity.Ok, now.AddMinutes(-30)))], _ => true, now));
        Assert.Equal((true, null), waves.Judge([.. Enumerable.Range(0, 5).Select(_ => Run(JobRunEntity.Ok, now.AddMinutes(-61)))], _ => true, now));
        // Läuft noch eines, wartet der Rest.
        Assert.False(waves.Judge([Run(JobRunEntity.Ok, now.AddHours(-5)), Run(JobRunEntity.Running, now.AddHours(-5))], _ => true, now).Go);
    }

    // ---- Feiertage ----
    [Fact]
    public void Feiertage_stimmen_je_Region()
    {
        DateTime D(int d, int m, int y = 2026) => new(y, m, d);
        var by = JobHolidays.Of("de-by", 2026);
        Assert.Superset(new HashSet<DateTime> { D(6, 1), D(3, 4), D(6, 4), D(14, 5), D(25, 5), D(4, 6), D(3, 10), D(1, 11) }, by.ToHashSet());
        Assert.DoesNotContain(D(31, 10), by);
        Assert.Contains(D(18, 11), JobHolidays.Of("de-sn", 2026));
        Assert.Contains(D(26, 10), JobHolidays.Of("at", 2026));
        Assert.DoesNotContain(D(3, 4), JobHolidays.Of("at", 2026));
        Assert.Contains(D(29, 3, 2027), JobHolidays.Of("de", 2027));
        Assert.Equal(9, JobHolidays.Of("de", 2026).Count);
    }

    [Fact]
    public void Eigene_Tage_gelten_jedes_Jahr_oder_einmal()
    {
        var day = JobHolidays.Calendar("", "24.12.\n2.1.2027");
        Assert.True(day(new(2026, 12, 24)) && day(new(2030, 12, 24)) && day(new(2027, 1, 2)));
        Assert.False(day(new(2028, 1, 2)) || day(new(2026, 12, 25)));
        Assert.Equal("Quatsch", JobHolidays.Read("24.12.\nQuatsch").Wrong);
    }
}
