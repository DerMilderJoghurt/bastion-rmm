using System.Text;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Server.Library;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Rückgaben aus Variablen des Skripts, ohne JSON am Ende.</summary>
public class ScriptVariableTests
{
    private static readonly ScriptSetupDto Wanted = new(Values: [new("Zugang", "password", "Geheim1"), new("Ort", "text", "Köln")], Return: ["knr", "Zugang"]), All = Wanted with { Return = null, All = true };
    private static string Line(string type, params string[] values) => type + " " + string.Join(' ', values.Select(v => Convert.ToBase64String(Encoding.UTF8.GetBytes(v))));
    private static string Show(IEnumerable<ScriptVariableDto> list) => string.Join(' ', list.Select(v => $"{v.Name}:{v.Type}={v.Value}{string.Join('|', v.Items ?? [])}"));

    [Fact]
    public void Agent_sends_only_what_was_asked_for_and_never_a_password()
    {
        var text = string.Join('\n', Line("text", "KNR", "00123"), Line("number", "anderes", "5"), Line("text", "Zugang", "Geheim1"), Line("text", "ApiToken", "abc"), Line("list", "teile", "a", "x Geheim1"), Line("secret", "s", ""), Line("text", "Ort", "Bonn"), "kein Base64 !");
        Assert.Equal("KNR:text=00123 Zugang:secret=", Show(ScriptVariables.Read(text, Wanted, null)));
        Assert.Equal("KNR:text=00123 anderes:number=5 ApiToken:secret= teile:list=a|x *** s:secret=", Show(ScriptVariables.Read(text, All, null)));
    }

    [Fact]
    public void Batch_reports_what_the_script_changed()
    {
        var before = ScriptVariables.Environment("Path=C:\\Windows\r\nOrt=Köln\r\n");
        Assert.Equal("knr:text=00=1 Path:text=C:\\x", Show(ScriptVariables.Read("\r\nPath=C:\\x\r\nOrt=Köln\r\nPROMPT=$P$G\r\nBASTION_CODE=0\r\nknr=00=1\r\n", All, before).OrderBy(v => v.Name)));
        var file = ScriptVariables.Batch("set knr=1\nexit /b 2", "#bastion-1#");
        Assert.Contains("@echo #bastion-1#\r\n@set\r\n@echo #bastion-1#\r\n@exit /b %BASTION_CODE%\r\n:bastion_script\r\n", file, StringComparison.Ordinal);
        Assert.EndsWith("set knr=1\r\nexit /b 2\r\n", file, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_agents_use_the_same_text()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "BastionRmm.slnx"))) root = Path.GetDirectoryName(root)!;
        Assert.Equal(File.ReadAllText(Path.Combine(root, "src/Bastion.Agent.Go/unix/basics/library_return.ps1")).ReplaceLineEndings("\n").TrimEnd(), ScriptVariables.PowerShell.ReplaceLineEndings("\n"));
        Assert.Contains("& $bastionR.run $bastionR\n", ScriptVariables.Start(ScriptRunner.LibraryStart).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PowerShell_returns_variables_even_after_exit()
    {
        if (OperatingSystem.IsWindows() || Bastion.Agent.Channels.ShellChannel.FindSystemPwsh() is null) return;
        var r = await ScriptRunner.RunAsync(Guid.NewGuid(), ScriptShells.PowerShell, "'hallo'; $knr='00123'; exit 2", TimeSpan.FromSeconds(60), Wanted with { Edition = ScriptSetupDto.Seven });
        Assert.Equal(("hallo", 2, "knr:text=00123 Zugang:secret="), (r.Output, r.ExitCode, Show(r.Variables!)));
        r = await ScriptRunner.RunAsync(Guid.NewGuid(), ScriptShells.PowerShell, "'x' * 300000; $knr=5", TimeSpan.FromSeconds(60), Wanted with { Edition = ScriptSetupDto.Seven });
        Assert.Equal((ScriptResultDto.MaxOutput, true, "knr:number=5 Zugang:secret="), (r.Output.Length, r.Truncated, Show(r.Variables!)));
        r = await ScriptRunner.RunAsync(Guid.NewGuid(), ScriptShells.PowerShell, "$knr=5", TimeSpan.FromSeconds(60), Wanted with { Edition = ScriptSetupDto.Seven, Return = null });
        Assert.Null(r.Variables);
    }

    // ---- Server ----

    private static readonly ScriptDefinition Definition = new() { Outputs = [new("knr", "Kundennummer", ScriptTypes.Text, Field: "knr"), new("frei", "Frei", ScriptTypes.Number), new("speicher.belegt", "Belegt", ScriptTypes.Number)] };
    private static (string State, string Values, string Text) After(string output, int code, params ScriptVariableDto[] variables)
    {
        var r = ScriptResults.WithVariables(Definition, new(Guid.NewGuid(), code, output, "", null, 1, Variables: variables));
        Assert.Null(r.Variables);
        var o = ScriptResults.Read(Definition, r);
        return (o.State, string.Join(' ', ScriptResults.Values(Definition, o.Data).Select(v => v.Value ?? "–")), o.Text);
    }

    [Fact]
    public void Server_takes_the_variable_when_the_script_prints_no_value()
    {
        Assert.Equal(("ok", "00123 8.5 –", "hallo"), After("hallo", 0, new("KNR", "text", "00123"), new("frei", "number", "8.5"), new("fremd", "text", "x")));
        // Was das Skript selbst ausgibt, geht vor, auch der Status.
        Assert.Equal(("warn", "aus JSON 8.5 7", ""), After("""{"status":"warning","output":{"knr":"aus JSON","speicher":{"belegt":7}}}""", 0, new("knr", "text", "00123"), new("frei", "number", "8.5")));
        Assert.Equal(("bad", "a, b – –", ""), After("", 1, new("knr", "list", "", ["a", "b"]), new("frei", "secret", ""), new("speicher", "object", "belegt=7")));
        Assert.Equal(("ok", "– – –", "x"), After("x", 0));
    }
}
