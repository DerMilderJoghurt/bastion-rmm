using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Baselines;
using Bastion.Server.Blocks;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Row = Bastion.Server.Baselines.BaselineService.Row;

namespace Bastion.Server.Demo;

/// <summary>Vorgaben der Demo (ab 0.113.0) mit ihrem Stand je Gerät und was die Geräte auf eine fertige Aktion antworten.</summary>
internal static class DemoBaselines
{
    private static readonly Lazy<Dictionary<string, DeviceBlock>> Known = new(() => BlockCatalog.All.SelectMany(b => new[] { b.Script.Definition!, b.Script.Definition!.Unix }.OfType<ScriptDefinition>().Where(d => d.Script.Length > 0).Select(d => (Plain(d.Script), b)))
        .DistinctBy(x => x.Item1).ToDictionary(x => x.Item1, x => x.b));
    private static string Plain(string text) => text.ReplaceLineEndings("\n").TrimEnd();

    /// <summary>Was auf einem Gerät stimmt oder abweicht. Immer dasselbe, damit Liste und Lauf zusammenpassen.</summary>
    private static List<Row> Rows(string block, DemoMachine m) => block switch
    {
        "windows" => [new("Bildschirm sperren", "ok", ""), m.Index % 7 == 2 ? new("Schnellstart", "diff", "Ist: an") : new("Schnellstart", "ok", ""), new("Vorschläge und Werbung", "ok", "")],
        "services" => [new("Spooler", "ok", ""), m.Index % 6 == 1 ? new("W32Time", "diff", "Läuft nicht") : new("W32Time", "ok", "")],
        "programs" => m.Index % 5 == 3 ? [new("Beispiel Toolbar", "diff", "Installiert, Version 4.2")] : [new("*Toolbar*", "ok", "Nicht installiert")],
        "drives" => [new("P:", "ok", @"\\hl-srv-01\projekte"), new("T:", "ok", @"\\hl-srv-01\tausch")],
        "cleanup" => [new("Temporäre Dateien", "ok", $"{0.4 + m.Index % 9 * .3:0.0} GB".Replace('.', ',')), new("Reste von Updates", "ok", $"{1.1 + m.Index % 4 * .7:0.0} GB".Replace('.', ','))],
        _ => [],
    };

    /// <summary>Antwort auf ein Skript, wenn es eine fertige Aktion ist.</summary>
    public static (string Output, int Code)? Play(DemoMachine m, string script)
    {
        if (!Known.Value.TryGetValue(Plain(script), out var block)) return null;
        var rows = Rows(block.Key, m);
        var off = rows.Where(r => r.State != "ok").Select(r => r.Name).ToList();
        JsonObject all = new()
        {
            ["status"] = off.Count > 0 ? "warn" : "ok", ["summary"] = off.Count > 0 ? "Abweichung: " + string.Join(", ", off) : "Alles wie vorgegeben",
            ["output"] = new JsonObject { ["rows"] = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject { ["name"] = r.Name, ["state"] = r.State, ["text"] = r.Text })]) },
        };
        return (all.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), off.Count > 0 ? 2 : 0);
    }

    public static async Task CreateAsync(BastionDbContext db, DemoData.World w)
    {
        void Add(string name, string block, string rule, string level, int age, string about, params (string Name, string Value)[] values)
        {
            var at = w.Now.AddDays(-age);
            db.Baselines.Add(new()
            {
                Id = DemoData.Id("baseline:" + name), Name = name, Description = about, Block = block, Level = level, Rules = [DemoData.Id("rule:" + rule)], CreatedUtc = at, CreatedBy = "k.probe", UpdatedUtc = at, UpdatedBy = "k.probe",
                ValuesJson = JsonSerializer.Serialize(values.ToDictionary(v => v.Name, v => new ScriptValue(ScriptValue.Fixed, v.Value)), JsonSerializerOptions.Web),
            });
        }
        Add("Bildschirm sperren und kein Schnellstart", "windows", "Notebooks", BaselineEntity.Report, 12, "Gilt für alle Notebooks.", ("sperreNach", "10"), ("schnellstart", "Aus"), ("werbung", "true"));
        Add("Wichtige Dienste laufen", "services", "Alle Windows-Server", BaselineEntity.Enforce, 30, "", ("dienste", "Spooler\nW32Time"), ("autostart", "true"));
        Add("Netzlaufwerke Demo Logistik", "drives", "Arbeitsplätze Demo Logistik", BaselineEntity.Enforce, 41, "", ("laufwerke", "P; \\\\hl-srv-01\\projekte; Projekte\nT; \\\\hl-srv-01\\tausch; Tausch"));
        Add("Keine Toolbars", "programs", "Arbeitsplätze Demo Logistik", BaselineEntity.Report, 8, "Erst einmal nur melden.", ("programme", "*Toolbar*"));
        await db.SaveChangesAsync();
        var book = await BaselineBook.LoadAsync(db, CancellationToken.None);
        foreach (var (device, hits) in book.Hits)
        {
            if (w.Machines.FirstOrDefault(m => m.Id == device) is not { } m) continue;
            foreach (var h in hits.Where(h => h.By is null))
            {
                // Was durchgesetzt wird, hat Bastion schon richtiggestellt.
                var enforced = h.Baseline.Level == BaselineEntity.Enforce;
                var rows = Rows(h.Baseline.Block, m).ConvertAll(r => enforced && r.State == "diff" ? r with { State = "changed", Text = "Gestartet" } : r);
                var (off, at) = (rows.Where(r => r.State != "ok").Select(r => r.Name).ToList(), w.Now.AddMinutes(-20 - m.Index * 7 % 200));
                db.BaselineStates.Add(new()
                {
                    AgentId = device, BaselineId = h.Baseline.Id, Block = h.Baseline.Block, State = off.Count > 0 && !enforced ? BaselineStateEntity.Differs : BaselineStateEntity.Ok, Applied = enforced, Revision = h.Baseline.Revision, Level = h.Baseline.Level,
                    Message = off.Count == 0 ? "Alles wie vorgegeben" : $"{(enforced ? "Geändert" : "Abweichung")}: {string.Join(", ", off)}", RowsJson = JsonSerializer.Serialize(rows, JsonSerializerOptions.Web), CheckedUtc = at, TriedUtc = at, SinceUtc = w.Now.AddDays(-1 - m.Index % 6),
                });
            }
        }
        await db.SaveChangesAsync();
    }
}
