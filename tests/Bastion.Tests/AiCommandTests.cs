using Bastion.Agent.Actions;
using Bastion.Server.Agents;
using Bastion.Server.Commands;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http;

namespace Bastion.Tests;

/// <summary>KI-Befehle (0.96.0): Skript je System, Stempel für den Plan, Vorlagen und die Ausführung am Gerät.</summary>
public class AiCommandTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private static AgentEntity Device(string os = "linux", string version = AgentFeatures.ScriptsMinVersion) => new() { Id = Guid.NewGuid(), Hostname = "SRV-01", OsPlatform = os, AgentVersion = version };
    private static ScriptOrder Order(string script = "df -h", bool changes = false, int seconds = 60, string shell = "bash") => new(Device(), Guid.NewGuid(), "Platz", shell, script, changes, seconds);

    [Fact]
    public void Every_system_gets_its_own_script()
    {
        var command = new AiCommandEntity { Name = "Platz", WindowsShell = ScriptShells.Cmd, WindowsScript = "dir", LinuxScript = "df -h" };
        Assert.Equal((ScriptShells.Cmd, "dir"), AiCommandService.For(command, "windows"));
        Assert.Equal((ScriptShells.Bash, "df -h"), AiCommandService.For(command, "linux"));
        Assert.Null(AiCommandService.For(command, "macos"));
        Assert.Null(AiCommandService.For(command, "opnsense"));
    }

    [Fact]
    public void Old_agents_and_other_systems_say_why_not()
    {
        Assert.Null(AiCommandService.Unable(Device()));
        Assert.Contains("0.92.1", AiCommandService.Unable(Device(version: "0.92.1")));
        Assert.Contains("keine Skripte", AiCommandService.Unable(Device("opnsense")));
    }

    /// <summary>Was der Benutzer im Plan gesehen hat, muss genau das sein, was läuft.</summary>
    [Fact]
    public void The_stamp_changes_with_everything_that_matters()
    {
        var stamp = Order().Stamp;
        Assert.Equal(stamp, Order().Stamp);
        Assert.All(new[] { Order("df -h; reboot"), Order(changes: true), Order(seconds: 61), Order(shell: "cmd") }, o => Assert.NotEqual(stamp, o.Stamp));
    }

    [Fact]
    public void The_guard_belongs_to_one_call()
    {
        var http = new DefaultHttpContext();
        Assert.Null(CommandGuard.Of(http));
        CommandGuard.Set(http, new("abc", true));
        Assert.Equal(new CommandGuard("abc", true), CommandGuard.Of(http));
        CommandGuard.Set(http, null);
        Assert.Null(CommandGuard.Of(http));
    }

    [Fact]
    public void State_of_a_run()
    {
        AiCommandRunEntity Run(int? code = null, string? problem = null, bool done = true) => new() { StartedUtc = T0, Seconds = 60, FinishedUtc = done ? T0.AddSeconds(3) : null, ExitCode = code, Problem = problem };
        Assert.Equal("ok", AiCommandService.StateOf(Run(0), T0));
        Assert.Equal("error", AiCommandService.StateOf(Run(1), T0));
        Assert.Equal("failed", AiCommandService.StateOf(Run(problem: "Zu lange"), T0));
        Assert.Equal("running", AiCommandService.StateOf(Run(done: false), T0.AddMinutes(1)));
        Assert.Equal("lost", AiCommandService.StateOf(Run(done: false), T0.AddMinutes(10)));
    }

    [Fact]
    public void Templates_fit_the_limits_and_only_the_named_ones_change_something()
    {
        var all = AiCommandTemplate.List;
        Assert.Equal(all.Count, all.Select(t => t.Name).Distinct().Count());
        Assert.All(all, t =>
        {
            Assert.InRange(t.Name.Length, 1, AiCommandService.MaxName);
            Assert.InRange(t.Description.Length, 1, AiCommandService.MaxDescription);
            Assert.InRange(t.Seconds, 1, ScriptResultDto.MaxSeconds);
            var scripts = new[] { t.Windows, t.Linux, t.Mac };
            Assert.Contains(scripts, s => s.Length > 0);
            Assert.All(scripts, s => Assert.True(s.Length <= ScriptResultDto.MaxScript));
        });
        Assert.Equal(["dnsflush", "gpupdate", "repair", "spooler", "temp", "timesync"], all.Where(t => t.Changes).Select(t => t.Key).Order());
        // „Nur lesen“ läuft ohne Rückfrage, deshalb darf dort nichts stehen, was etwas ändert.
        Assert.All(all.Where(t => !t.Changes).SelectMany(t => new[] { t.Windows, t.Linux, t.Mac }),
            script => Assert.DoesNotMatch(@"(?i)(^|[\s;|&(])(rm|del|(Remove|Set|Stop|Restart|Clear|New)-\w+|systemctl (start|stop|restart|enable|disable)|reboot|shutdown|kill|format(?!-))\b", script));
    }

    // ---- Am Gerät ----

    private static Task<ScriptResultDto> Run(string script, int seconds = 20) => ScriptRunner.RunAsync(Guid.NewGuid(), ScriptShells.Bash, script, TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task Output_errors_and_code_come_back()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run("echo \"Größe: 5\"\nfor i in 1 2; do\n  echo \"$i\"\ndone\necho schlecht >&2\nexit 3");
        Assert.Equal(("Größe: 5\n1\n2", "schlecht", 3, null), (result.Output, result.Errors, result.ExitCode, result.Problem));
        Assert.False(result.TimedOut || result.Truncated);
    }

    [Fact]
    public async Task A_script_that_hangs_is_ended()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run("echo da\nsleep 30", 1);
        Assert.True(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.Equal("da", result.Output);
        Assert.Contains("1 Sekunden", result.Problem);
        Assert.InRange(result.Milliseconds, 900, 10_000);
    }

    [Fact]
    public async Task Long_output_is_cut_and_input_never_waits()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run("read x; head -c 300000 /dev/zero | tr '\\0' 'a'");
        Assert.True(result.Truncated);
        Assert.Equal(ScriptResultDto.MaxOutput, result.Output.Length);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public void Batch_files_have_windows_line_ends_and_utf8()
        => Assert.Equal("@echo off\r\n@chcp 65001>nul\r\necho a\r\necho b\r\n", ScriptRunner.Batch("echo a\necho b"));
}
