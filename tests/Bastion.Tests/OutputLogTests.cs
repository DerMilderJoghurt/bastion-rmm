using Bastion.Agent.Actions;

namespace Bastion.Tests;

public sealed class OutputLogTests
{
    [Fact]
    public void Carriage_return_overwrites_the_line_even_across_chunks()
    {
        var log = new OutputLog();
        foreach (var chunk in new[] { "Start\r\n(Lese ... 5%\r", "(Lese ... 60%\r", "(Lese ... fertig)\nEnde" }) log.Add(chunk);
        log.Line("[ende] Exit-Code 0");
        Assert.Equal("Start\n(Lese ... fertig)\nEnde\n[ende] Exit-Code 0\n", log.ToString());
    }

    [Fact]
    public void Keeps_the_end_and_drops_colors_and_spinners()
    {
        var log = new OutputLog(10);
        log.Add("0123456789abc");
        Assert.Equal("3456789abc", log.ToString());
        log.Clear();
        log.Add("\u001b[32mok\u001b[0m\n-\n\\\nx");
        Assert.Equal("ok\nx", log.ToString());
    }

    [Fact]
    public async Task Output_is_visible_while_the_program_still_runs()
    {
        if (OperatingSystem.IsWindows()) return;
        var log = new OutputLog();
        var run = log.RunAsync(new System.Diagnostics.ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "echo eins; sleep 1; echo zwei; exit 3" } }, TimeSpan.FromSeconds(20));
        for (var i = 0; i < 40 && log.ToString().Length == 0; i++) await Task.Delay(20);
        Assert.Equal("eins\n", log.ToString());
        Assert.Equal((3, "eins\nzwei\n"), await run);
    }
}
