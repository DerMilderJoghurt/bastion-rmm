using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Server.Checks.Server;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.ServerRoles;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Hinweise, Kacheln und Karten der Dienste (0.105.0), gelesen aus den Beispieldaten der Demo.</summary>
public partial class ServiceInsightTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);
    private static readonly Language English = new LanguageStore().Find("en")!;

    private static readonly Lazy<List<(string Device, ServerService Service, ServiceStateDto State)>> Demo = new(() =>
    {
        List<(string, ServerService, ServiceStateDto)> all = [];
        foreach (var m in DemoMachine.All())
            foreach (var key in DemoServices.Of(m))
                all.Add((m.Name, ServerServices.Find(key)!, ServiceStore.Read(DemoServices.State(m, key, Now).ToJsonString())!));
        return all;
    });

    [GeneratedRegex("[äöüß]|(?<![A-Za-z])(der|die|das|dem|den|und|nicht|kein|keine|wird|werden|für|mit|bitte|wurde|noch|auf|ist|sind|von|zu|bei|nur|alle|davon|läuft|frei|belegt|Tage|Stunden|Tagen|Benutzer|Ja|Nein|Nie|An|Aus)(?![A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex German();
    [GeneratedRegex("„[^“]*“|“[^”]*”|‹[^›]*›")] private static partial Regex Quoted();

    [Fact]
    public void The_demo_shows_every_service() => Assert.Empty(ServerServices.All.Select(s => s.Key).Except(Demo.Value.Select(d => d.Service.Key)));

    [Fact]
    public void Example_rows_fit_the_description()
    {
        List<string> wrong = [];
        foreach (var (device, service, state) in Demo.Value)
            foreach (var (name, rows) in state.Tables)
            {
                if ((service.Table(name) ?? new[] { ServerServices.ServiceTable, ServerServices.RunTable }.FirstOrDefault(t => t.Key == name)) is not { } table) { wrong.Add($"{service.Key}.{name}: Tabelle unbekannt"); continue; }
                var known = table.Columns.Select(c => c.Key).Append("id").Append("instance").ToHashSet();
                wrong.AddRange(rows.SelectMany(r => r.Keys).Distinct().Where(k => !known.Contains(k)).Select(k => $"{device}: {service.Key}.{name}.{k}"));
            }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong.Distinct()));
    }

    /// <summary>Jeder Hinweis, jede Kachel, jede Karte und jeder Zustand in einer Tabelle hat eine englische Fassung.</summary>
    [Fact]
    public void Everything_a_service_says_exists_in_english()
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        void Look(string where, string? text)
        {
            if (string.IsNullOrEmpty(text) || !German().IsMatch(Quoted().Replace(text, ""))) return;
            var said = English.Say(text);
            if (said == text || German().IsMatch(Quoted().Replace(said, ""))) missing.Add($"{where}: {text} => {said}");
        }
        foreach (var (_, service, state) in Demo.Value)
        {
            var i = ServiceInsights.Of(service, state, Now);
            Look(service.Key, i.Stand);
            // Was unter einem gescheiterten Job steht, hat der SQL Server selbst geschrieben.
            foreach (var h in i.Hints) { Look(service.Key, h.Title); if (!(service.Key == "mssql" && h.Table == "jobs")) Look(service.Key, h.Text); }
            foreach (var t in i.Tiles) { Look(service.Key, t.Title); Look(service.Key, t.Value); Look(service.Key, t.Text); }
            foreach (var c in i.Cards) { Look(service.Key, c.Title); foreach (var f in c.Facts) { Look(service.Key, f.Title); if (f.Type != "mono") Look(service.Key, f.Value); } }
            foreach (var (name, rows) in state.Tables)
                foreach (var column in service.Table(name)?.Columns.Where(c => c.Type == "badge") ?? [])
                    foreach (var row in rows) Look($"{service.Key}.{name}.{column.Key}", InsightBuilder.Text(row, column.Key));
        }
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    /// <summary>Ein Hinweis führt zu einer Zeile, die es gibt, und zu einer Aktion, die dort auch geht.</summary>
    [Fact]
    public void Hints_lead_to_something_that_works()
    {
        foreach (var (device, service, state) in Demo.Value)
            foreach (var h in ServiceInsights.Of(service, state, Now).Hints)
            {
                var name = $"{device}, {service.Key}: {h.Title}";
                if (h.Table.Length > 0 && h.Table != ServerServices.ServiceTable.Key && h.Table != ServerServices.RunTable.Key) Assert.True(service.Table(h.Table) is not null, name);
                var row = h.Id.Length == 0 ? null : state.Tables[h.Table].SingleOrDefault(r => InsightBuilder.Text(r, "id") == h.Id);
                if (h.Id.Length > 0) Assert.True(row is not null, name);
                if (h.Op.Length == 0) continue;
                Assert.True(service.Op(h.Op) is not null || service.AllOps.Any(o => o.Key == h.Op), $"{name}, {h.Op}");
                // Darf Bastion am SQL Server nichts einstellen, heißt der Knopf „Ansehen“ und führt zur Zeile.
                if (InsightBuilder.Text(row ?? [], "can") == "0") continue;
                if (row is not null && service.Op(h.Op) is { } op && op.Table == h.Table) Assert.True(ServiceRules.Fits(op.When, row), $"{name}, {h.Op}");
            }
    }

    // ---- Einzelne Regeln ----
    private static ServiceInsight Of(string service, string json) => ServiceInsights.Of(ServerServices.Find(service)!, ServiceStore.Read(json)!, Now);
    private static long Ms(double days) => Now.AddDays(days).ToUnixTimeMilliseconds();

    [Theory]
    // Bis Agent 0.103.0 zählten die eingebauten Pakete ohne Obergrenze mit.
    [InlineData("4294967295", "0", "Keine installiert", false)]
    [InlineData("0", "0", "Keine installiert", false)]
    [InlineData("25", "10", "25, davon 10 vergeben", true)]
    public void Built_in_licenses_are_not_licenses(string all, string used, string text, bool kinds)
    {
        var card = Of("rds", $$"""{"facts":{"licenseHost":true,"licenses":{{all}},"licensesUsed":{{used}},"licenseKinds":"Windows Server 2022"},"tables":{"sessions":[],"profiles":[]} }""").Cards.Single(c => c.Title == "Lizenzen");
        Assert.Equal(text, card.Facts.Single(f => f.Title == "Lizenzen auf diesem Server").Value);
        Assert.Equal(kinds, card.Facts.Any(f => f.Title == "Gültig für"));
    }

    [Fact]
    public void An_expired_revocation_list_is_red_and_offers_a_new_one()
    {
        var hint = Of("ca", $$"""{"tables":{"crls":[{"id":"1","title":"Liste","kind":"Vollständig","until":{{Ms(-0.1)}} }],"templates":[],"issued":[],"requests":[]} }""").Worst!;
        Assert.Equal(("bad", "Die Sperrliste ist abgelaufen", "crl.publish"), (hint.Tone, hint.Title, hint.Op));
        Assert.Null(Of("ca", $$"""{"tables":{"crls":[{"id":"1","title":"Liste","kind":"Vollständig","until":{{Ms(6)}} }],"templates":[],"issued":[],"requests":[]} }""").Worst);
    }

    [Theory] // Stimmen, davon weg, Zeuge, was noch ausfallen darf
    [InlineData(2, false, "Keiner")]
    [InlineData(2, true, "1 Knoten")]
    [InlineData(3, false, "1 Knoten")]
    [InlineData(4, true, "2 Knoten")]
    [InlineData(5, false, "2 Knoten")]
    public void The_cluster_says_how_many_nodes_may_fail(int nodes, bool witness, string expected)
    {
        var rows = string.Join(',', Enumerable.Range(1, nodes).Select(n => $$"""{"id":"n{{n}}","title":"N{{n}}","stateKey":"Up","votes":"Ja"}"""));
        var i = Of("cluster", $$"""{"facts":{"witness":"{{(witness ? "Dateifreigabe" : "Keiner")}}","witnessOk":{{(witness ? 1 : 0)}},"witnessVote":1},"tables":{"nodes":[{{rows}}],"roles":[],"disks":[],"networks":[]} }""");
        Assert.Equal(expected, i.Tiles.Single(t => t.Title == "Ausfall verkraftbar").Value);
    }

    [Fact]
    public void Too_little_memory_for_a_failed_node_counts_only_with_numbers_from_all()
    {
        static string State(string last) => $$"""{"tables":{"nodes":[{"id":"a","title":"A","stateKey":"Up","memory":100,"memoryUsed":80},{"id":"b","title":"B","stateKey":"Up"{{last}} }],"roles":[],"disks":[],"networks":[]} }""";
        Assert.Contains(Of("cluster", State(",\"memory\":100,\"memoryUsed\":60")).Hints, h => h.Title == "Fällt ein Knoten aus, reicht der Speicher nicht");
        Assert.DoesNotContain(Of("cluster", State("")).Hints, h => h.Title.StartsWith("Fällt ein Knoten aus", StringComparison.Ordinal));
    }

    [Fact]
    public void A_copy_that_was_never_tested_is_mentioned()
    {
        static ServiceInsight Vm(string test) => Of("replica", $$"""{"tables":{"vms":[{"id":"v","title":"DC","side":"primary","stateKey":"Replicating","state":"Läuft","tone":"ok"{{test}} }],"free":[]} }""");
        Assert.Contains(Vm("").Hints, h => h.Title == "„DC“ wurde noch nie getestet" && h.Op == "replica.test");
        Assert.Empty(Vm($",\"test\":{Ms(-30)}").Hints);
        Assert.Contains(Vm($",\"test\":{Ms(-240)}").Hints, h => h.Title == "Der letzte Test von „DC“ ist 8 Monate her");
    }

    // ---- Check „Serverrollen“ ----
    private static ServerMeasure Measure(params (string, string)[] input) => new(new SensorInput(input.ToDictionary(i => i.Item1, i => i.Item2)), Now, true, null, null);

    [Fact]
    public void The_check_reports_what_the_page_shows()
    {
        var dns = ServerServices.Find("dns")!;
        ServiceHint[] hints = [new("warn", "Gelb", "Warum gelb"), new("bad", "Rot", "Warum rot"), new("info", "Nur so", "")];
        var all = new[] { (dns, (IReadOnlyList<ServiceHint>)hints) };
        var strict = ServiceSensor.Evaluate(all, false, Measure(("warnings", "false")));
        Assert.Equal(SensorStatus.Error, strict.Status);
        Assert.DoesNotContain("Gelb", strict.Detail ?? "");
        var quiet = ServiceSensor.Evaluate([(dns, [hints[0]])], true, Measure(("warnings", "false")));
        Assert.Equal((SensorStatus.Ok, "Nichts Rotes, 1 gelber Hinweis"), (quiet.Status, quiet.Message));
        Assert.Equal(SensorStatus.Warning, ServiceSensor.Evaluate([(dns, [hints[0]])], true, Measure(("warnings", "true"))).Status);
        Assert.NotEqual(SensorStatus.Ok, ServiceSensor.Evaluate([], true, Measure()).Status);
    }

    [Fact]
    public void The_check_offers_every_service()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/Bastion.Server/Checks/Server/sensors/serverroles.json");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var offered = Regex.Matches(File.ReadAllText(path), "\"value\"\\s*:\\s*\"([a-z0-9]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.DoesNotContain(ServerServices.All, s => !offered.Contains(s.Key));
    }
}
