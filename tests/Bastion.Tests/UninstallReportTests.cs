using System.Net;
using System.Text.Json;
using Bastion.Agent.Uninstall;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Pages.Devices;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Das Gerät bleibt stehen, bis der Agent wirklich weg ist, sonst steht dort der Grund (ab 0.98.0).</summary>
public sealed class UninstallReportTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("bastion-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void State_follows_the_uninstall()
    {
        Assert.Null(RemovalState.Of(new AgentEntity()));
        Assert.Equal(RemovalState.Waiting, RemovalState.Of(new() { RemovalRequestedUtc = Now })!.Key);
        Assert.Equal((RemovalState.Running, "Wird deinstalliert"), RemovalState.Of(new() { RemovalRequestedUtc = Now, UninstallStartedUtc = Now }) is { } r ? (r.Key, r.Label) : default);
        var silent = new AgentEntity { RemovalRequestedUtc = Now, UninstallStartedUtc = Now, UninstallFailedUtc = Now, UninstallFailureJson = new UninstallFailure(UninstallFailure.Silent).ToJson() };
        Assert.Equal((RemovalState.Failed, "Deinstallation nicht bestätigt"), RemovalState.Of(silent) is { } s ? (s.Key, s.Label) : default);
        silent.UninstallFailureJson = "{}";
        Assert.Equal("Deinstallation fehlgeschlagen", RemovalState.Of(silent)!.Label);
    }

    [Fact]
    public void Deadline_counts_from_the_last_attempt()
    {
        Assert.Null(RemovalState.Deadline(new(), TimeSpan.FromDays(7)));
        Assert.Equal(Now.AddDays(7), RemovalState.Deadline(new() { RemovalRequestedUtc = Now }, TimeSpan.FromDays(7)));
        Assert.Equal(Now.AddDays(9), RemovalState.Deadline(new() { RemovalRequestedUtc = Now, UninstallStartedUtc = Now.AddDays(2) }, TimeSpan.FromDays(7)));
    }

    [Fact]
    public void Report_from_the_device_is_cleaned_up()
    {
        var left = Enumerable.Repeat(new UninstallLeftDto(UninstallLeft.Program, "C:\\Program\0 Files " + new string('x', 5000)), 50).Prepend(new("erfunden", "x")).Append(null!).ToList();
        var failure = UninstallFailure.From(new(Guid.NewGuid(), "t", false, left, 1, "\0" + new string('a', 50_000) + "ENDE"));
        Assert.Equal(20, failure.Left!.Count);
        Assert.All(failure.Left, l => Assert.True(l.Kind == UninstallLeft.Program && l.Detail!.Length <= 501 && !l.Detail.Contains('\0')));
        Assert.True(failure.Log!.Length <= 20_001 && failure.Log.EndsWith("ENDE", StringComparison.Ordinal));
        Assert.DoesNotContain("\\u0000", failure.ToJson());
        Assert.Equal(failure.Code, UninstallFailure.Parse(failure.ToJson())!.Code);
        Assert.Null(UninstallFailure.Parse("kaputt"));
    }

    [Fact]
    public void Cause_says_what_is_wrong()
    {
        var other = UninstallFailure.From(new(Guid.NewGuid(), "t", false, [new(UninstallLeft.Other, "RustDesk ließ sich nicht entfernen")], 1));
        Assert.True(other.Gone);
        Assert.Equal("Der Agent ist weg, aber nicht alles ließ sich entfernen. · RustDesk ließ sich nicht entfernen · Code 1", other.Sentence);
        var both = UninstallFailure.From(new(Guid.NewGuid(), "t", false, [new(UninstallLeft.Other, "x"), new(UninstallLeft.Program, "/opt/bastion-agent")]));
        Assert.True(both.Gone); // ohne Dienst startet ihn nichts mehr
        Assert.False(UninstallFailure.From(new(Guid.NewGuid(), "t", false, [new(UninstallLeft.Program, "x"), new(UninstallLeft.Service, "BastionAgent")])).Gone);
        Assert.Equal("Der Programmordner ist noch da: /opt/bastion-agent", both.Causes.Last());
        Assert.True(UninstallFailure.From(new(Guid.NewGuid(), "t", false, [new(UninstallLeft.Data, "/var/lib/bastion-agent")])).Gone);
        Assert.DoesNotContain("Summary", both.ToJson());
        Assert.False(UninstallFailure.From(new(Guid.NewGuid(), "t", false)).Gone);
    }

    [Fact]
    public void Windows_script_reports_at_the_end()
    {
        var (install, data) = OperatingSystem.IsWindows() ? (@"C:\Program Files\BastionRMM", @"C:\ProgramData\BastionRMM") : ("/c/Program Files/BastionRMM", "/c/ProgramData/BastionRMM");
        const string folder = @"C:\Windows\Temp\bastion-uninstall-1";
        var script = AgentUninstaller.WindowsScript(install, data, folder + @"\uninstall.ps1", folder);
        Assert.DoesNotContain("\n", script.Replace("\r\n", ""));
        var order = new[] { "chcp 65001", $"-Quiet -ResultFile \"{folder}\\problems.txt\" >\"{folder}\\output.txt\" 2>&1", $">\"{folder}\\code.txt\" echo %errorlevel%", "sc.exe delete BastionAgent >nul", $"rmdir /s /q \"{data}\"", "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + folder, $"\"{folder}\\bastion-uninstall.exe\" report-uninstall \"{folder}\"", $"rmdir /s /q \"{folder}\"" }
            .Select(x => script.IndexOf(x, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.DoesNotContain("report-uninstall", AgentUninstaller.WindowsScript(install, data, folder + ".ps1"));
        Assert.Contains("[string] $ResultFile", UninstallScripts.Script("windows"));
    }

    /// <summary>Hält nur noch ein Programm eine Datei fest, ist der Agent trotzdem weg. „Erneut versuchen“ käme dort nie an.</summary>
    [Fact]
    public void Locked_rest_is_deleted_at_the_next_restart()
    {
        const string path = @"C:\Program Files\BastionRMM";
        var failure = UninstallFailure.From(new(Guid.NewGuid(), "t", false, [new(UninstallLeft.Program, path)], 1, AtRestart: true));
        Assert.True(UninstallFailure.Parse(failure.ToJson()) is { Gone: true, AtRestart: true, Label: "Agent weg, Rest geblieben" });
        Assert.StartsWith("Den Rest löscht Windows beim nächsten Neustart", failure.Advice, StringComparison.Ordinal);
        Assert.StartsWith("Ohne Dienst", (failure with { AtRestart = false }).Advice, StringComparison.Ordinal);
        var agent = new AgentEntity { RemovalRequestedUtc = Now, UninstallStartedUtc = Now, UninstallFailedUtc = Now, UninstallFailureJson = failure.ToJson() };
        Assert.True(RemovalState.Of(agent) is { Key: RemovalState.Failed, Gone: true } && UninstallFailure.IsGone(agent));
        // Bis zur ersten 0.98.0 stand „Gone“ fest im Eintrag.
        Assert.True(UninstallFailure.Parse("""{"Reason":"reported","Gone":false,"Left":[{"Kind":"program","Detail":"x"}]}""")!.Gone);
        Assert.False(new UninstallFailure(UninstallFailure.Silent).Gone);
    }

    [Fact]
    public void Restart_task_spares_a_new_installation()
    {
        var path = OperatingSystem.IsWindows() ? @"C:\Program Files\BastionRMM" : "/c/Program Files/BastionRMM";
        var task = System.Xml.Linq.XDocument.Parse(RestartCleanup.TaskXml([path]).Replace("encoding=\"UTF-16\"", ""));
        var arguments = task.Descendants().Single(e => e.Name.LocalName == "Arguments").Value;
        Assert.Equal($"/d /c \"sc.exe query BastionAgent >nul 2>&1 || (rmdir /s /q \"{path}\") & schtasks.exe /delete /tn BastionAgentCleanup /f >nul 2>&1\"", arguments);
        Assert.Throws<InvalidOperationException>(() => RestartCleanup.TaskXml(["/c/Windows"]));
        foreach (var script in new[] { "install", "uninstall" }) Assert.Contains($"'{RestartCleanup.TaskName}'", File.ReadAllText(Path.Combine(PackagingTests.RepoRoot(), "packaging", "windows", script + ".ps1")));
    }

    [Fact]
    public async Task Schedules_the_rest_unless_the_agent_still_runs()
    {
        var job = Job() with { DataDir = Path.Combine(_folder, "data") }; // ohne „bastion“ im Namen löscht das Programm den Ordner nicht selbst
        Directory.CreateDirectory(job.DataDir);
        List<string> asked = [];
        Task<string?> AtRestart(IReadOnlyList<string> paths) { asked.AddRange(paths); return Task.FromResult<string?>(null); }
        Assert.False((await UninstallReporter.CollectAsync(_folder, job, () => [new(UninstallLeft.Process, "BastionAgent")], TimeSpan.Zero, AtRestart)).AtRestart);
        Assert.Empty(asked);
        var report = await UninstallReporter.CollectAsync(_folder, job, () => [], TimeSpan.Zero, AtRestart);
        Assert.True(report is { Ok: false, AtRestart: true } && asked.SequenceEqual([job.DataDir]));
        var failed = await UninstallReporter.CollectAsync(_folder, job, () => [], TimeSpan.Zero, _ => Task.FromResult<string?>("geht nicht"));
        Assert.True(!failed.AtRestart && failed.Log!.Contains("geht nicht"));
    }

    private UninstallReporter.Job Job(string server = "https://rmm.example.com") => new(server, "", Guid.NewGuid(), "beleg", Path.Combine(_folder, "bastion-program"), Path.Combine(_folder, "bastion-data"), ["Notiz"]);

    [Fact]
    public async Task Collects_what_is_left()
    {
        var job = Job();
        Directory.CreateDirectory(job.DataDir); // gibt nichts die Datei frei, löscht der letzte Versuch den Rest
        await File.WriteAllTextAsync(Path.Combine(_folder, UninstallReporter.OutputFile), "RustDesk wird entfernt\r\n");
        await File.WriteAllTextAsync(Path.Combine(_folder, UninstallReporter.CodeFile), "0 \r\n");
        var done = await UninstallReporter.CollectAsync(_folder, job, () => [new(UninstallLeft.Service, "BastionAgent")], TimeSpan.Zero);
        Assert.True(done.Ok && done.Code == 0 && !Directory.Exists(job.DataDir));
        Assert.Equal("Notiz\nRustDesk wird entfernt", done.Log);
        Assert.Equal(UninstallLeft.Service, Assert.Single(done.Left!).Kind);

        Assert.False((await UninstallReporter.CollectAsync(_folder, job, () => [new(UninstallLeft.Process, "BastionAgent")], TimeSpan.Zero)).Ok);
        await File.WriteAllTextAsync(Path.Combine(_folder, UninstallReporter.ProblemsFile), "RustDesk ließ sich nicht entfernen\r\n");
        var other = await UninstallReporter.CollectAsync(_folder, job, () => [], TimeSpan.Zero);
        Assert.False(other.Ok);
        Assert.Equal(new UninstallLeftDto(UninstallLeft.Other, "RustDesk ließ sich nicht entfernen"), Assert.Single(other.Left!));
    }

    [Theory]
    [InlineData(new[] { 503, 204 }, true)]
    [InlineData(new[] { 404, 204 }, false)]
    public async Task Sends_until_the_server_answers(int[] answers, bool sent)
    {
        var (listener, port) = Listen();
        using var _ = listener;
        var job = Job($"http://127.0.0.1:{port}");
        var send = UninstallReporter.SendAsync(job, new(job.AgentId, job.Ticket, true), TimeSpan.FromSeconds(20));
        foreach (var code in sent ? answers : answers[..1])
        {
            var call = await listener.GetContextAsync();
            Assert.Equal(AgentProtocol.UninstalledPath, call.Request.Url!.AbsolutePath);
            Assert.Equal(job.Ticket, (await JsonSerializer.DeserializeAsync<UninstallReportDto>(call.Request.InputStream, JsonSerializerOptions.Web))!.Ticket);
            call.Response.StatusCode = code;
            call.Response.Close();
        }
        Assert.Equal(sent, await send);
    }

    /// <summary>HttpListener sucht sich keinen freien Port selbst. Ist der gewählte belegt, kommt der nächste dran.</summary>
    private static (HttpListener Listener, int Port) Listen()
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = Random.Shared.Next(20000, 40000);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (HttpListenerException) when (attempt < 50) { listener.Close(); }
        }
    }

    /// <summary>Auf Englisch steht „remove“ im Dialog. Der Server nahm bis zur 0.97.2 trotzdem nur „entfernen“ an.</summary>
    [Fact]
    public void Confirmation_accepts_the_word_shown()
    {
        var before = Texts.Current;
        try
        {
            Texts.Current = new(Language.German, DateStyle.German);
            Assert.Equal("entfernen", DetailsModel.ShownWord);
            Assert.False(DetailsModel.Confirms("remove"));
            Texts.Current = new(new LanguageStore().Find("en")!, DateStyle.German);
            Assert.Equal("remove", DetailsModel.ShownWord);
            Assert.True(DetailsModel.Confirms(" Remove "));
            Assert.True(DetailsModel.Confirms("entfernen"));
            Assert.False(DetailsModel.Confirms(null));
            Assert.False(DetailsModel.Confirms("löschen"));
        }
        finally { Texts.Current = before; }
    }
}
