using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Skripte aus der Bibliothek am Gerät (ab Agent 0.106.0): Eingaben, Kennwörter und die richtige PowerShell.</summary>
public sealed class ScriptAgentTests
{
    private static Task<ScriptResultDto> Run(string shell, string script, params ScriptValueDto[] values)
        => ScriptRunner.RunAsync(Guid.NewGuid(), shell, script, TimeSpan.FromSeconds(60), new(ScriptSetupDto.Seven, Values: values));

    private static bool NoPowerShell => OperatingSystem.IsWindows() || Agent.Channels.ShellChannel.FindSystemPwsh() is null;

    [Fact]
    public async Task Bash_sees_inputs_as_variables_and_passwords_never_come_back()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(ScriptShells.Bash, "echo \"$Ordner|$Alt\"\necho \"pw=$Zugang\" >&2\nprintf %s \"$Zugang\" | base64\nenv | grep BASTION", new("Ordner", "text", "/tmp/a b; ls"), new("Alt", "number", "30"), new("Zugang", "password", "Geheim\"1"));
        Assert.Equal("/tmp/a b; ls|30\n***", result.Output);
        Assert.Equal("pw=***", result.Errors);
        Assert.EndsWith("sh", result.Program);
    }

    [Fact]
    public async Task Long_scripts_travel_in_parts()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(ScriptShells.Bash, "# " + new string('ü', 95_000) + "\necho fertig");
        Assert.Equal(("fertig", 0), (result.Output, result.ExitCode));
    }

    [Fact]
    public async Task PowerShell_gets_parameters_with_their_types()
    {
        if (NoPowerShell) return;
        var result = await Run(ScriptShells.PowerShell, """
            [CmdletBinding()]
            param([int]$Grenze = 10, [switch]$Alles, [datetime]$Ab, [string]$Text, [securestring]$Zugang, [string]$Ohne = 'Vorgabe')
            "$Grenze $Alles $($Ab.ToString('dd.MM.yyyy')) $Text $($Zugang.GetType().Name) $Ohne $Frei $($Frei.GetType().Name)"
            [Net.NetworkCredential]::new('', $Zugang).Password
            (Get-Variable bastion*).Count
            @{ frei_gb = 8.4 } | ConvertTo-Json -Compress
            exit 2
            """, new("Grenze", "number", "25"), new("Alles", "bool", "true"), new("Ab", "date", "2026-12-31"), new("Text", "text", "2026-12-28T10:00:00 'ä' $(1)"), new("Zugang", "password", "sehr geheim"), new("Frei", "number", "7"));
        Assert.Equal("25 True 31.12.2026 2026-12-28T10:00:00 'ä' $(1) SecureString Vorgabe 7 Int64\n***\n2\n{\"frei_gb\":8.4}", result.Output.ReplaceLineEndings("\n"));
        Assert.Equal((2, ""), (result.ExitCode, result.Errors));
    }

    [Fact]
    public async Task A_missing_edition_is_named_and_nothing_else_starts()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var setup in new[] { new ScriptSetupDto(ScriptSetupDto.Five), new ScriptSetupDto(ScriptSetupDto.Seven, 32) })
        {
            var result = await ScriptRunner.RunAsync(Guid.NewGuid(), ScriptShells.PowerShell, "'da'", TimeSpan.FromSeconds(20), setup);
            Assert.Null(result.ExitCode);
            Assert.Equal("", result.Output);
            Assert.Contains("nur unter Windows", result.Problem);
        }
    }

    [Fact]
    public void Masking_covers_the_usual_forms_and_leaves_short_ones()
    {
        string[] secrets = ["a\\b\"c", "x"];
        Assert.Equal("*** *** xyz", ScriptMask.Apply("a\\b\"c a\\\\b\\\"c xyz", secrets));
        Assert.Equal("***", ScriptMask.Apply(Uri.EscapeDataString(secrets[0]), secrets));
        Assert.Equal("", ScriptMask.Apply(null, secrets));
    }

    [Theory]
    [InlineData("Grenze", true)]
    [InlineData("_x1", true)]
    [InlineData("1x", false)]
    [InlineData("a-b", false)]
    [InlineData("path", false)]
    [InlineData("LD_PRELOAD", false)]
    [InlineData("BASTION_SCRIPT", false)]
    [InlineData("args", false)]
    [InlineData("a\n", false)]
    public void Names_cannot_change_how_the_script_starts(string name, bool good) => Assert.Equal(good, ScriptNames.Valid(name));

    [Fact]
    public void Only_plain_scripts_run_on_older_agents()
    {
        Assert.True(ScriptSetupDto.Plain(ScriptShells.PowerShell, "x", new()));
        Assert.True(ScriptSetupDto.Plain(ScriptShells.Bash, "x", new(ScriptSetupDto.Seven, 32)));
        foreach (var setup in new[] { new ScriptSetupDto(ScriptSetupDto.Seven), new(Bits: 32), new(User: true), new(Values: [new("a", "text", "")]) }) Assert.False(ScriptSetupDto.Plain(ScriptShells.PowerShell, "x", setup));
        Assert.False(ScriptSetupDto.Plain(ScriptShells.Bash, new string('x', 30_001), new()));
        Assert.Equal(new ScriptSetupDto(ScriptSetupDto.Seven, 32, true), ScriptSetupDto.Parse(JsonSerializer.Serialize(new ScriptSetupDto(ScriptSetupDto.Seven, 32, true), JsonSerializerOptions.Web)));
    }
}
