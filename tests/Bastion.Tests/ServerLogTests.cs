using Bastion.Server.Upkeep;

namespace Bastion.Tests;

/// <summary>Protokolle von Bastion und PostgreSQL auf der Wartungsseite (0.76.1).</summary>
public class ServerLogTests
{
    private static void InFolder(Action<string> act)
    {
        var dir = Directory.CreateTempSubdirectory("bastion-log-");
        try { act(dir.FullName); } finally { dir.Delete(true); }
    }

    [Fact]
    public void Pages_have_no_gaps_and_no_doubles() => InFolder(folder =>
    {
        var logs = new LogFiles(folder, "bastion");
        var (yesterday, today) = (new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 25));
        for (var i = 0; i < 30; i++) logs.Add(i < 12 ? yesterday : today, $"{(i < 12 ? "2026-12-24" : "2026-12-25")} 10:00:{i:00} {(i % 5 == 0 ? "ERROR" : "INFO")} Test: Zeile {i}");
        var all = new List<string>();
        var page = logs.Older(null, new(), 7);
        var end = page.After;
        while (true) { all.InsertRange(0, page.Lines.Select(l => l.Text)); if (page.Before is null) break; page = logs.Older(page.Before, new(), 7); }
        Assert.Equal(30, all.Count);
        Assert.Equal(Enumerable.Range(0, 30).Select(i => $"Zeile {i}"), all.Select(t => t[t.IndexOf("Zeile", StringComparison.Ordinal)..]));
        Assert.Empty(logs.Newer(end, new(), 10).Lines);
        logs.Add(today, "2026-12-25 11:00:00 INFO Test: neu");
        Assert.EndsWith("neu", Assert.Single(logs.Newer(end, new(), 10).Lines).Text);
        Assert.Equal(6, logs.Older(null, new("error"), 100).Lines.Count);
        Assert.Single(logs.Older(null, new(Search: "zeile 17"), 100).Lines);
        logs.Clean(today, 0, long.MaxValue);
        logs.Close();
        Assert.All(logs.Parts(), p => Assert.Contains("2026-12-25", p.Part));
    });

    [Theory]
    [InlineData("2026-12-25-001:0", true)]
    [InlineData("../../etc/passwd:0", false)]
    [InlineData("2026-12-25-001", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Positions_name_only_own_files(string? position, bool expected) => Assert.Equal(expected, LogFiles.IsPosition(position));

    [Fact]
    public void Postgres_lines_become_entries()
    {
        var entries = PostgresLog.Entries("""
            2026-12-25 03:00:01.123 UTC [77] LOG:  checkpoint starting: time
            2026-12-25 03:00:02.456 UTC [78] ERROR:  relation "x" does not exist at character 15
            2026-12-25 03:00:02.456 UTC [78] STATEMENT:  select * from x
            	where a = 1
            2026-12-25 03:00:03 UTC [79] FATAL:  the database system is shutting down
            """).ToList();
        Assert.Equal(3, entries.Count);
        Assert.Equal("2026-12-25 03:00:01.123", entries[0].At);
        Assert.Contains("ERROR [78]: relation", entries[1].Entry);
        Assert.Contains("STATEMENT: select * from x", entries[1].Entry);
        Assert.Contains("where a = 1", entries[1].Entry);
        Assert.Empty(PostgresLog.Entries(""));
    }

    [Fact]
    public void Shown_lines_are_those_of_the_compose_file()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "docker-compose.yml"))) root = Path.GetDirectoryName(root)!;
        Assert.Contains(PostgresLog.Compose.ReplaceLineEndings("\n"), File.ReadAllText(Path.Combine(root, "docker-compose.yml")).ReplaceLineEndings("\n"));
    }
}
