using System.IO.Compression;
using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform.Inventory;
using Bastion.Server.Agents;
using Bastion.Server.Pages.Devices;
using Bastion.Server.Queue;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Ausgeschaltete Geräte, das Agent-Log auf dem Server, Defender-Ausnahmen und einzelne Sicherungsläufe (ab 0.74.0).</summary>
public class DeviceOffTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    // ---- Verfügbarkeit ----
    private static AvailabilityReport Night(string? kind) => AvailabilityReport.Build([(Now.AddDays(-3), Now.AddHours(-10), kind), (Now.AddHours(-2), null, null)], Now.AddDays(-3), Now, TimeZoneInfo.Utc);

    [Fact]
    public void Switched_off_is_no_outage()
    {
        var r = Night(ShutdownKind.Shutdown);
        Assert.Equal(100, r.Percent);
        Assert.Empty(r.Outages);
        var night = Assert.Single(r.Recent, s => s.Down);
        Assert.Equal((Now.AddHours(-10), Now.AddHours(-2)), (night.Start, night.End));
        Assert.Equal(TimeSpan.FromHours(8), r.DayBars[^1].DownTime);
        Assert.Equal(TimeSpan.FromHours(4), r.DayBars[^1].MeasuredTime);
    }

    [Fact]
    public void Without_an_agent_nobody_knows()
    {
        var r = Night(ShutdownKind.Removed);
        Assert.Equal(100, r.Percent);
        Assert.Empty(r.Outages);
        Assert.Null(Assert.Single(r.Recent, s => s.Online != true).Online);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ShutdownKind.Restart)]
    public void A_lost_connection_or_an_endless_restart_is(string? kind)
    {
        var r = Night(kind);
        Assert.True(r.Percent < 100);
        Assert.Equal(TimeSpan.FromHours(8), Assert.Single(r.Outages).Duration);
        Assert.DoesNotContain(r.Recent, s => s.Down);
    }

    [Fact]
    public void A_day_switched_off_all_along_has_its_own_colour()
    {
        var r = AvailabilityReport.Build([(Now.AddDays(-5), Now.AddDays(-3), ShutdownKind.Shutdown)], Now.AddDays(-5), Now, TimeZoneInfo.Utc);
        Assert.Equal("down", r.DayBars[^1].Class);
        Assert.Null(r.DayBars[^1].Percent);
    }

    [Fact]
    public void Uptime_ends_with_the_device()
    {
        var boot = Now.AddHours(-20);
        Assert.Contains("dann heruntergefahren", DetailsModel.UpText(boot, Now.AddHours(-14), down: true));
        Assert.DoesNotContain("heruntergefahren", DetailsModel.UpText(boot, null, down: false));
    }

    // ---- Agent-Log ----
    private static string Line(int second, string text, string level = "INFO ") => $"2026-12-21 10:00:{second:00} {level} {text}\n";

    [Fact]
    public void The_log_goes_to_the_server_piece_by_piece()
    {
        var folder = Directory.CreateTempSubdirectory("bastion-log").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "agent-2026-12-20-001.log"), Line(1, "gestern"));
            var today = Path.Combine(folder, "agent-2026-12-21-001.log");
            File.WriteAllText(today, Line(1, "eins") + "  noch eins\n" + Line(2, "zwei"));
            var log = new LogFile(folder);
            var all = new StringBuilder();
            string? position = null;
            for (var i = 0; i < 20 && log.Next(position, 60) is { } part; i++)
            {
                Assert.NotNull(AgentLogPart.DayOf(part.To));
                Assert.EndsWith("\n", Encoding.UTF8.GetString(part.Text));
                all.Append(Encoding.UTF8.GetString(part.Text));
                position = part.To;
            }
            Assert.Equal(Line(1, "gestern") + Line(1, "eins") + "  noch eins\n" + Line(2, "zwei"), all.ToString());
            Assert.Null(log.Next(position, 60));
            File.AppendAllText(today, Line(3, "drei"));
            Assert.Equal(Line(3, "drei"), Encoding.UTF8.GetString(log.Next(position, 1000)!.Value.Text));
            // Neu installiert: Die Datei ist kürzer als die bekannte Stelle und zählt von vorn.
            File.WriteAllText(today, Line(9, "neu"));
            Assert.Equal(Line(9, "neu"), Encoding.UTF8.GetString(log.Next(position, 1000)!.Value.Text));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Theory]
    [InlineData("agent-2026-12-21-001.log:15", true)]
    [InlineData("agent-2026-13-21-001.log:15", false)]
    [InlineData("../agent-2026-12-21-001.log:15", false)]
    [InlineData("agent-2026-12-21-001.log:15\n", false)]
    [InlineData(null, false)]
    public void Only_real_positions_count(string? position, bool valid) => Assert.Equal(valid, AgentLogPart.DayOf(position) is not null);

    [Theory]
    [InlineData("Fehler: password=geheim123 abgelehnt", "Fehler: password=••• abgelehnt")]
    [InlineData("""{"token":"abc123","name":"x"}""", """{"token":"•••","name":"x"}""")]
    [InlineData("GET https://anna:geheim@paket.example/index", "GET https://anna:•••@paket.example/index")]
    [InlineData("Authorization: Bearer abcdefghijklmnop", "Authorization: Bearer •••")]
    [InlineData("Dienst=Spooler neu gestartet", "Dienst=Spooler neu gestartet")]
    public void Secrets_are_masked(string line, string expected) => Assert.Equal(expected, LogSecrets.Mask(line));

    [Fact]
    public void Broken_or_huge_pieces_are_refused()
    {
        Assert.Null(AgentLogs.Read([1, 2, 3]));
        Assert.Null(AgentLogs.Read(AgentLogs.Pack(new string('x', 3 * AgentLogPart.MaxText))));
        Assert.Equal("a•••\n".Replace("a•••", "pwd=•••"), AgentLogs.Read(AgentLogs.Pack("pwd=x\0y")));
        Assert.Equal("Zeile ä\n", AgentLogs.Unpack(AgentLogs.Pack("Zeile ä\n")));
    }

    // ---- Defender ----
    [Theory]
    [InlineData("path", @"D:\Daten\", @"D:\Daten")]
    [InlineData("path", "\"C:/Beispiel\"", @"C:\Beispiel")]
    [InlineData("path", @"C:\", @"C:\")]
    [InlineData("extension", "*.bak", "bak")]
    public void Exclusions_are_cleaned(string kind, string value, string expected) => Assert.Equal(expected, DefenderExclusions.Clean(kind, value));

    [Theory]
    [InlineData("path", @"D:\Daten")]
    [InlineData("path", @"\\server\freigabe\ordner")]
    [InlineData("path", @"%ProgramData%\Beispiel")]
    [InlineData("path", @"C:\Beispiel\*\cache")]
    [InlineData("extension", "bak")]
    [InlineData("extension", "ba?")]
    [InlineData("process", "beispiel.exe")]
    [InlineData("process", @"C:\Beispiel\programm.exe")]
    public void Valid_exclusions(string kind, string value) => Assert.Null(DefenderExclusions.Error(kind, value));

    [Theory]
    [InlineData("path", "")]
    [InlineData("path", "Daten")]
    [InlineData("path", @"*:\Daten")]
    [InlineData("path", @"C:\a\..\b")]
    [InlineData("path", @"C:\*\*\*\*\*\*\*")]
    [InlineData("path", "C:\\a\nb")]
    [InlineData("extension", "")]
    [InlineData("extension", "???")]
    [InlineData("extension", @"C:\bak")]
    [InlineData("process", "beispiel")]
    [InlineData("ip", "192.0.2.1")]
    public void Invalid_exclusions(string kind, string value) => Assert.NotNull(DefenderExclusions.Error(kind, value));

    [Fact]
    public void Policy_entries_keep_their_zeros()
    {
        Assert.Equal(@"D:\Daten10", DefenderExclusions.WithoutValue(@"D:\Daten10=0"));
        Assert.Equal(@"D:\Daten10", DefenderExclusions.WithoutValue(@"D:\Daten10"));
    }

    [Theory]
    [InlineData(true, "done|Normal|True", true, "eingetragen")]
    [InlineData(true, "Hinweis\ndone|Passive Mode|False", true, "neben einem anderen Virenschutz")]
    [InlineData(true, "ignored|Normal|True", false, "Manipulationsschutz")]
    [InlineData(false, "ignored|Normal|False", false, "Richtlinie")]
    [InlineData(true, "off", false, "läuft auf diesem Gerät nicht")]
    [InlineData(true, "missing", false, "nicht installiert")]
    public void Defender_says_what_happened(bool save, string output, bool ok, string text)
    {
#pragma warning disable CA1416 // Nur die Antwort, ohne Windows
        var r = DefenderActions.Answer(save, output, null);
#pragma warning restore CA1416
        Assert.Equal(ok, r.Ok);
        Assert.Contains(text, r.Message);
    }

    [Fact]
    public void Exclusions_need_their_own_right() => Assert.Equal(["save", "delete"], SystemOps.Allowed(DefenderExclusions.Area, p => p == Bastion.Server.Users.Permissions.DefenderManage));

    // ---- Ein Lauf einer Sicherung ----
    [Fact]
    public void Details_of_a_run_stay_when_the_agent_no_longer_sends_them()
    {
        var start = Now.AddDays(-1).ToUnixTimeMilliseconds();
        string Run(string more) => $$"""[{"product":"P","title":"A","start":{{start}},"state":"Erfolgreich"{{more}}}]""";
        var stored = AreaRows.KeepRuns(Run(""","log":"alt","read":5"""), Run(""), Now);
        var row = Assert.Single(AreaRows.Read(stored));
        Assert.Equal(("alt", 5L), (row["log"], row["read"]));
        // In Listen steht nur, dass es mehr gibt.
        var shown = Assert.Single(AreaRows.Read(AreaRows.Short(BackupAreas.Runs, stored)));
        Assert.False(shown.ContainsKey("log"));
        Assert.Equal(1L, shown["more"]);
        Assert.False(Assert.Single(AreaRows.Read(AreaRows.Short(BackupAreas.Runs, Run("")))).ContainsKey("more"));
    }

    [Fact]
    public void Errors_come_first_when_the_log_is_too_long()
    {
        var lines = Enumerable.Range(0, 300).Select(i => i == 250 ? "10:00:00  Failed: Ziel fehlt" : $"10:00:00  Schritt {i}").ToList();
        var text = BackupText.Fit(lines, 1000)!;
        Assert.True(text.Length <= 1000);
        Assert.EndsWith("Failed: Ziel fehlt", text);
        Assert.StartsWith("10:00:00  Schritt 0\n", text);
        Assert.Null(BackupText.Fit([]));
        Assert.Equal("Netzwerk", BackupText.Neck("Network"));
        Assert.Null(BackupText.Neck("NotDefined"));
    }

    [Fact]
    public void Runs_from_veeam_with_machines()
    {
        const string Json = """[{"id":"1","name":"Täglich","type":"job","target":"NAS","runs":[{"start":1766300000000,"end":1766303600000,"result":"bad","read":100,"speed":50,"neck":"Source","log":["08:00:00  Job started"],"objects":[{"name":"SRV\t1","result":"bad","processed":10,"seconds":65,"note":"Zeile\neins"}]}]}]""";
#pragma warning disable CA1416 // Nur die Auswertung, ohne Windows
        var row = Assert.Single(BackupJobs.RunRows(BackupJobs.Parse(Json, BackupAreas.VeeamServer)));
#pragma warning restore CA1416
        Assert.Equal("SRV 1\tbad\t10\t\t\t65\tZeile eins", row.Text("objects"));
        Assert.Equal(("08:00:00  Job started", "Quelle", "NAS"), (row.Text("log"), row.Text("neck"), row.Text("target")));
        Assert.Equal((100L, 50L), (row["read"], row["speed"]));
    }

    [Fact]
    public void Lines_from_the_log_of_the_veeam_agent()
    {
        var found = VeeamAgent.Notable(["[05.01.2024 10:05:54] <01> Info     Job was started.", "[05.01.2024 10:05:55] <21> Error    Unable to subscribe.", "[05.01.2024 10:05:55.123] <21> Error    Unable to subscribe.", "ohne Zeit", """[05.01.2024 14:51:11] <16> Info         Session result: "Failed"."""]);
        Assert.Equal([(new DateTime(2024, 1, 5, 10, 5, 55), "Error: Unable to subscribe."), (new DateTime(2024, 1, 5, 14, 51, 11), "Session result: \"Failed\".")], found);
    }
}
