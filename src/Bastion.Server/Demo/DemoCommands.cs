using Bastion.Server.Commands;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>KI-Befehle in der Demo (ab 0.96.0). Es läuft nie ein Skript: Zu einigen Vorlagen gibt es eine erfundene Ausgabe, sonst steht dort, dass es die Demo ist.</summary>
internal static class DemoCommands
{
    private static readonly string[] Released = ["overview", "disks", "errors", "services", "dnsflush"], Own = ["ports", "spooler"];

    public static void Create(BastionDbContext db, DemoData.World w)
    {
        foreach (var t in AiCommandTemplate.List.Where(t => Released.Contains(t.Key) || Own.Contains(t.Key)))
            db.AiCommands.Add(new()
            {
                Id = DemoData.Id("command:" + t.Key), Name = t.Name, Description = t.Description, WindowsShell = t.WindowsShell, WindowsScript = t.Windows, LinuxScript = t.Linux, MacScript = t.Mac, Changes = t.Changes, Seconds = t.Seconds,
                AiAllowed = Released.Contains(t.Key), CreatedUtc = w.Now.AddDays(-9), CreatedBy = DemoMode.UserName, UpdatedUtc = w.Now.AddDays(-2), UpdatedBy = DemoMode.UserName,
            });
    }

    public static ScriptResultDto Play(DemoMachine m, IReadOnlyList<DriveDto> drives, Guid run, string script, DateTimeOffset now)
        => (DemoScripts.Play(m, drives, script) ?? DemoBaselines.Play(m, script)) is var (output, code) ? new(run, code, output, "", null, 900 + m.Index * 53 % 2400) : new(run, 0, Output(m, drives, script, now), "", null, 400 + m.Index * 37 % 900);

    private static string Output(DemoMachine m, IReadOnlyList<DriveDto> drives, string script, DateTimeOffset now)
    {
        var key = AiCommandTemplate.List.FirstOrDefault(t => t.Windows == script || t.Linux == script || t.Mac == script)?.Key;
        static string Gb(long bytes) => (bytes / 1073741824d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return key switch
        {
            "overview" => $"Computer     : {m.Name}\nSystem       : {m.Os}\nModel        : {m.Maker} {m.Model}\nUptime       : {3 + m.Index % 20}.07:42\nProcessor    : {m.Cpu}\nCpuLoad      : {4 + m.Index * 7 % 30} %\nMemoryGB     : {m.Ram}\nMemoryFreeGB : {(m.Ram * 0.42).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}",
            "disks" => $"{"Drive",-12}{"SizeGB",10}{"FreeGB",10}{"FreePercent",13}\n" + string.Join('\n', drives.Where(d => d.TotalBytes > 0).Select(d => $"{d.Name,-12}{Gb(d.TotalBytes),10}{Gb(d.FreeBytes),10}{(d.FreeBytes * 100d / d.TotalBytes).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),13}")),
            "errors" => $"{now.AddHours(-3):yyyy-MM-dd HH:mm:ss}  {(m.Windows ? "Service Control Manager  7031  The Print Spooler service terminated unexpectedly." : "cups.service: Main process exited, code=exited, status=1/FAILURE")}",
            "services" => m.Windows ? "Name     DisplayName     State     ExitCode\n----     -----------     -----     --------\nSpooler  Print Spooler   Stopped          0" : "0 loaded units listed.",
            "dnsflush" => "OK",
            _ => Texts.Say("In der Demo läuft kein Skript. Hier steht sonst, was es am Gerät ausgibt."),
        };
    }
}
