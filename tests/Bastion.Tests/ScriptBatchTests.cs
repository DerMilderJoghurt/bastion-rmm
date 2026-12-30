using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Selbst eingegebene Skripte und Skripte auf mehreren Geräten (ab 0.117.0).</summary>
public class ScriptBatchTests
{
    [Theory]
    [InlineData("powershell", "5", 64, "windows")]
    [InlineData("powershell", "7", 32, "windows")]
    [InlineData("powershell", "7", 64, "windows,linux,macos")]
    [InlineData("cmd", null, null, "windows")]
    [InlineData("bash", null, null, "linux,macos")]
    [InlineData(null, null, null, "windows")]
    public void TypedScriptRunsWhereItsLanguageExists(string? shell, string? edition, int? bits, string platforms)
    {
        var (d, problem) = ScriptBatches.Own(shell, edition, bits, false, null, "echo hallo\r\n");
        Assert.Null(problem);
        Assert.Equal(platforms.Split(','), d!.Platforms);
        Assert.Equal(("echo hallo", 300), (d.Script, d.Seconds));
        Assert.Empty(d.Inputs);
    }

    [Theory]
    [InlineData("powershell", 60, "  \n")]
    [InlineData("python", 60, "print(1)")]
    [InlineData("bash", 0, "ls")]
    [InlineData("bash", ScriptResultDto.MaxSeconds + 1, "ls")]
    public void TypedScriptIsChecked(string shell, int seconds, string text) => Assert.NotNull(ScriptBatches.Own(shell, null, null, false, seconds, text).Problem);

    [Fact]
    public void StateOfEachDevice()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var batch = new ScriptBatchEntity { CreatedUtc = now.AddMinutes(-1) };
        Assert.Equal("waiting", ScriptBatches.StateOf(batch, new(), null, now));
        // Der Server wurde dazwischen neu gestartet, da kommt nichts mehr.
        Assert.Equal("skipped", ScriptBatches.StateOf(batch, new(), null, now.AddHours(1)));
        Assert.Equal("skipped", ScriptBatches.StateOf(batch, new() { Problem = "Offline" }, null, now));
        Assert.Equal("unknown", ScriptBatches.StateOf(batch, new() { RunId = Guid.NewGuid() }, null, now));
        var run = new ScriptRunEntity { StartedUtc = now, Seconds = 60 };
        Assert.Equal("running", ScriptBatches.StateOf(batch, new() { RunId = run.Id }, run, now));
        Assert.Equal("lost", ScriptBatches.StateOf(batch, new() { RunId = run.Id }, run, now.AddHours(1)));
        run.FinishedUtc = now; run.State = "ok";
        Assert.Equal("ok", ScriptBatches.StateOf(batch, new() { RunId = run.Id }, run, now.AddHours(1)));
    }
}
