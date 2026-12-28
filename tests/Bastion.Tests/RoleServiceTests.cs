using System.Text.RegularExpressions;
using Bastion.Agent.Roles;
using Bastion.Server.Infrastructure;
using Bastion.Server.ServerRoles;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Dienste im Reiter „Serverrollen“ (0.104.0): Beschreibung, Skripte und was der Agent aus Protokollen und Diensten liest.</summary>
public class RoleServiceTests
{
    private static readonly HashSet<string> FieldTypes = ["text", "lines", "int", "bool", "choice", "ip", "ips", "mac", "host", "path", "unc", "file", "account", "time", "id", "secret"];

    public static TheoryData<string> Keys => [.. ServerServices.All.Select(s => s.Key)];
    /// <summary>Dienste, die der Agent für Windows mit einem Skript liest.</summary>
    public static TheoryData<string> Scripts => ["mssql", "exchange", "web", "dhcp", "dns", "files", "print", "rds", "wsus", "ca", "cluster", "replica"];

    // ---- Beschreibung ----
    [Theory, MemberData(nameof(Keys))]
    public void Every_service_is_described_without_gaps(string key)
    {
        var s = ServerServices.Find(key)!;
        Assert.Equal(s.Tables.Count, s.Tables.Select(t => t.Key).Distinct().Count());
        Assert.Equal(s.Ops.Count, s.Ops.Select(o => o.Key).Distinct().Count());
        if (s.Instances.Length > 0) Assert.NotNull(s.Table(s.Instances));
        foreach (var t in s.Tables)
        {
            Assert.Equal(t.Columns.Count, t.Columns.Select(c => c.Key).Distinct().Count());
            Assert.All(t.Filter ?? [], f => Assert.Contains(t.Columns, c => c.Key == f));
            Assert.All(t.Columns, c => Assert.True(c.Type == "hidden" || c.Title.Length > 0, $"{key}.{t.Key}.{c.Key} hat keine Überschrift"));
        }
        foreach (var op in s.Ops)
        {
            var name = $"{key}.{op.Key}";
            Assert.True(op.Table.Length == 0 || s.Table(op.Table) is not null, name);
            Assert.True(op.Check.Length == 0 || s.Op(op.Check) is { Query: true }, name);
            // Bedingungen und Vorgaben greifen auf Spalten zu, die auch wirklich ankommen.
            if (op.Table.Length > 0)
            {
                var columns = s.Table(op.Table)!.Columns.Select(c => c.Key).Append("id").ToHashSet();
                Assert.All(op.When.Split(';', StringSplitOptions.RemoveEmptyEntries), w => Assert.True(columns.Contains(w.Split('=')[0].TrimEnd('!')), $"{name}: {w}"));
                Assert.All(op.Fields.Where(f => f.From.Length > 0), f => Assert.True(columns.Contains(f.From), $"{name}: {f.From}"));
            }
            foreach (var f in op.Fields)
            {
                Assert.True(FieldTypes.Contains(f.Type), $"{name}.{f.Key}: {f.Type}");
                Assert.True(f.Type != "choice" || f.Choices is { Count: > 0 }, $"{name}.{f.Key}");
                Assert.True(f.Rows.Length == 0 || s.Table(f.Rows) is not null, $"{name}.{f.Key}");
                // Sonst stünde das Kennwort im Plan, den ein KI-Programm vor einer Änderung zu sehen bekommt.
                if (f.Type == "secret") Assert.Matches("passw|kennwort|secret|token", f.Key.ToLowerInvariant());
            }
            // Ein Kennwort wird nie vorgemerkt, und wer löscht oder unterbricht, fragt vorher nach.
            Assert.False(op.Later && op.Fields.Any(f => f.Type == "secret"), name);
            if (op.Danger) Assert.EndsWith("…", op.Title);
            if (op.Query) Assert.False(op.Danger || op.Later || op.Long, name);
        }
    }

    [Fact]
    public void Every_service_has_a_menu_entry_rights_and_an_agent()
    {
        foreach (var s in ServerServices.All)
        {
            // Sitzungen und Hyper-V gab es schon vorher, dort sitzen der Terminalserver und die Replikation mit drin.
            if (s.Key is "rds" or "replica") Assert.Contains(ServerRoleBook.All, r => r.Key == ServerRoleBook.TabOf(s.Key) && r.Kinds.Contains(s.Kind));
            else Assert.Contains(ServerRoleBook.All, r => r.Service == s.Key);
            Assert.NotNull(RoleServices.Find(s.Key));
            Assert.Contains(Permissions.All, p => p.Key.StartsWith(s.Kind + ".", StringComparison.Ordinal));
        }
        // Wer wem schreibt, ist persönlich und hat ein eigenes Recht.
        Assert.Contains(Permissions.All, p => p.Key == "srv.exchange.trace");
        Assert.True(ServerServices.Exchange.Op("mail.trace")!.Noted);
    }

    // ---- Skripte ----
    [Theory, MemberData(nameof(Scripts))]
    public void Every_action_has_its_part_in_the_script(string key)
    {
        var script = PowerShellService.Script(key);
        var there = Regex.Matches(script, @"\$ops\['([^']+)'\]").Select(m => m.Groups[1].Value).ToHashSet();
        // Die Protokolle liest der Agent selbst, und Konfigurationsdateien gibt es nur bei nginx, Apache und Caddy unter Linux.
        // Sitzungen steuert der Agent ohne PowerShell. Rückstau und geplantes Umschalten setzt der Server aus Schritten an zwei Geräten zusammen.
        HashSet<string> other = key switch
        {
            "web" => ["error.lines", "config.check", "instance.reload"], "rds" => ["session.message", "session.disconnect", "session.logoff"], "files" => ["dfsr.count"], "replica" => ["failover.planned"], _ => [],
        };
        Assert.DoesNotContain(ServerServices.Find(key)!.Ops, o => !there.Contains(o.Key) && !other.Contains(o.Key));
        Assert.DoesNotContain(there, k => ServerServices.Find(key)!.Op(k) is null);
    }

    /// <summary>
    /// PowerShell liest „ und “ wie ein gewöhnliches Anführungszeichen und beendet damit den Text. Auch „?:“, „??“ und „&amp;&amp;“ kennt Windows PowerShell 5.1 nicht.
    /// </summary>
    [Theory, MemberData(nameof(Scripts))]
    public void Scripts_run_in_windows_powershell(string key)
    {
        foreach (var (line, i) in PowerShellService.Script(key).Split('\n').Select((l, i) => (l, i + 1)))
        {
            if (line.TrimStart().StartsWith('#')) continue;
            // Was in einfachen Anführungszeichen steht, darf alles enthalten.
            var code = Regex.Replace(line, "'(?:[^']|'')*'", "''");
            Assert.False(Regex.IsMatch(code, "\"[^\"]*[„“”][^\"]*\""), $"{key}, Zeile {i}: {line.Trim()}");
            Assert.False(Regex.IsMatch(Regex.Replace(code, "\"[^\"]*\"", "\"\""), @"\?\?|&&|\|\||\?\."), $"{key}, Zeile {i}: {line.Trim()}");
        }
    }

    [Theory, MemberData(nameof(Scripts))]
    public void Scripts_never_touch_private_keys(string key)
        => Assert.DoesNotMatch(@"(?i)Export-PfxCertificate|\.PrivateKey|GetRSAPrivateKey|ExportPkcs", PowerShellService.Script(key));

    // ---- Protokolle vom IIS ----
    private const string Fields = "#Fields: date time s-ip cs-method cs-uri-stem cs-uri-query s-port cs-username c-ip cs(User-Agent) sc-status sc-substatus sc-win32-status time-taken";
    private static readonly DateTimeOffset Since = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private static List<WebHit> Parse(params string[] lines) => [.. WebLogs.Parse(new StringReader(string.Join("\r\n", lines)), "2", "", Since)];

    [Fact]
    public void Only_errors_of_the_last_day_count()
    {
        var hits = Parse("#Software: Microsoft Internet Information Services 10.0", Fields,
            "2026-12-27 11:59:59 192.0.2.10 GET /alt - 443 - 198.51.100.7 Mozilla 500 0 0 12",
            "2026-12-27 12:00:01 192.0.2.10 GET /shop q=geheim 443 max 198.51.100.7 Mozilla 500 19 0 12",
            "2026-12-27 12:00:02 192.0.2.10 GET /gut - 443 - 198.51.100.7 Mozilla 200 0 0 12",
            "2026-12-27 12:00:03 192.0.2.10 GET /kurz");
        var hit = Assert.Single(hits);
        Assert.Equal(("2", "GET", "/shop", 500, 19, "500.19"), (hit.Site, hit.Method, hit.Path, hit.Code, hit.Sub, hit.Shown));
    }

    [Fact]
    public void Errors_the_web_server_never_saw_name_their_site_themselves()
    {
        var hit = Assert.Single(Parse("#Fields: date time c-ip c-port s-ip s-port cs-version cs-method cs-uri sc-status s-siteid s-reason s-queuename", "2026-12-28 01:00:00 198.51.100.7 50123 192.0.2.10 443 HTTP/1.1 GET /shop/?id=4 503 7 AppOffline Shop"));
        Assert.Equal(("7", "/shop/", 503), (hit.Site, hit.Path, hit.Code));
    }

    [Theory]
    [InlineData("/kunde/4711/rechnung.pdf", "/kunde/…/rechnung.pdf")]
    [InlineData("/abmelden/max@firma.example", "/abmelden/…")]
    [InlineData("/a?kennwort=geheim", "/a")]
    [InlineData("/s;jsessionid=ABC", "/s")]
    [InlineData("/f/0f8fad5b-d9cb-469f-a165-70867728950e", "/f/…")]
    [InlineData("/v2/liste", "/v2/liste")]
    public void Addresses_lose_everything_personal(string path, string shown) => Assert.Equal(shown, WebLogs.Quiet(path));

    [Fact]
    public void Same_errors_fall_together_and_open_again()
    {
        var names = new Dictionary<string, string> { ["2"] = "Shop" };
        var hits = new[] { 1, 2, 3 }.Select(h => new WebHit("2", Since.AddHours(h), "GET", "/shop", 500, 19)).Append(new("2", Since.AddHours(4), "GET", "/fehlt", 404, 0)).Append(new("9", Since.AddHours(5), "GET", "/shop", 500, 19)).ToList();
        var rows = WebLogs.Rows(hits, names);
        Assert.Equal([3L, 1L, 1L], rows.Select(r => r["count"]));
        Assert.Equal(("Shop", "500.19", "bad"), (rows[0]["site"], rows[0]["code"], rows[0]["tone"]));
        Assert.Equal(3, WebRoleService.LinesOf((string)rows[0]["id"]!, hits, names).Count);
        Assert.Empty(WebRoleService.LinesOf("kaputt", hits, names));
        Assert.All(new[] { 400, 401, 403, 404, 405, 408, 413, 500, 502, 503, 504, 507, 418 }, c => Assert.NotEmpty(WebLogs.Meaning(c, 0)));
    }

    // ---- Umzug aus dem Reiter „System“ ----
    [Theory]
    [InlineData("sql", "mssql")]
    [InlineData("websites", "web")]
    [InlineData("exchange", "exchange")]
    [InlineData("dhcp", "dhcp")]
    [InlineData("dns", "dns")]
    [InlineData("shares", "files")]
    [InlineData("printers", "print")]
    public void An_area_moves_only_where_the_service_is_shown(string area, string service)
    {
        var item = SystemMenu.All.Single(i => i.Key == area);
        ShownRole[] roles = [new(ServerRoleBook.All.Single(r => r.Service == service), null)];
        Assert.False(SystemMenu.Shows(item.Kind, roles));
        Assert.Equal(ServerRoleBook.TabOf(service), SystemMenu.TabOf(item, roles));
        // Ältere Agents melden den Dienst nicht, dann bleibt alles, wo es war.
        Assert.True(SystemMenu.Shows(item.Kind, []));
        Assert.Equal($"system#{area}", SystemMenu.TabOf(item, []));
    }

    // ---- Dienste unter Windows ----
    [Theory]
    [InlineData(@"""C:\Program Files\PostgreSQL\16\bin\pg_ctl.exe"" runservice -N ""pg16"" -D ""D:\Daten\16"" -w", @"C:\Program Files\PostgreSQL\16\bin\pg_ctl.exe", @"D:\Daten\16")]
    [InlineData(@"C:\mysql\bin\mysqld.exe --datadir=C:/mysql/data/ MySQL", @"C:\mysql\bin\mysqld.exe", @"C:\mysql\data")]
    [InlineData(@"""C:\MariaDB\bin\mysqld.exe"" ""--defaults-file=C:\MariaDB\data\my.ini"" ""MariaDB""", @"C:\MariaDB\bin\mysqld.exe", @"E:\Datenbank")]
    public void Finds_program_and_data_of_a_service(string command, string program, string folder)
    {
        Assert.Equal(program, ServicePrograms.ProgramOf(command));
        Assert.Equal(folder, DatabaseRoleService.DataFolder(command, f => f == @"C:\MariaDB\data\my.ini" ? "[mysqld]\r\ndatadir=E:/Datenbank/\r\nport=3306\r\n" : null));
    }

    [Theory]
    [InlineData(@"C:\pg\bin\pg_ctl.exe", "postgresql-x64-13", "13.4", "PostgreSQL", "2025-11-13")]
    [InlineData(@"C:\m\bin\mysqld.exe", "MySQL80", "8.0.36", "MySQL", "2026-04-30")]
    [InlineData(@"C:\MariaDB 10.11\bin\mysqld.exe", "MariaDB", "10.11.6.0", "MariaDB", "2028-02-16")]
    [InlineData(@"C:\pg\bin\postgres.exe", "neu", "99.1", "PostgreSQL", null)]
    public void Knows_the_product_and_how_long_it_is_supported(string program, string display, string version, string name, string? until)
    {
        var p = new ServiceProgram("dienst", display, program, program, version);
        var found = DatabaseRoleService.Product(p);
        Assert.Equal((name, version, until), (found.Name, found.Version, found.Until?.ToString("yyyy-MM-dd")));
        var row = DatabaseRoleService.Row(p, false, @"D:\Daten", 5);
        Assert.Equal(("Gestoppt", "bad", 0L, 1L), (row["state"], row["tone"], row["can"], row["restart"]));
    }
}
