using System.Text.Json;
using Bastion.Agent.Actions.Autostart;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Cronjobs mit ihrem ganzen Zeitplan (ab 0.79.0). Tabellen der Benutzer ändert das Programm crontab, Dateien in /etc/cron.d und /etc/crontab der Agent.
/// Vor jeder Änderung prüft er, dass die Zeile noch so dasteht, und hebt die alte Fassung der Datei auf.
/// </summary>
internal static class CronActions
{
    internal sealed record Entry(string File, string? Owner, CronTable.Job Job, string? Comment);
    internal sealed record Saved(string What, string File, string? Owner, string Text);
    public const string Kind = "cron";

    private static readonly string[] Spools = OperatingSystem.IsMacOS() ? ["/usr/lib/cron/tabs"] : LinuxAutostart.Spools;

    internal static List<Entry> Jobs()
    {
        var jobs = new List<Entry>();
        if (OperatingSystem.IsLinux()) foreach (var file in new[] { "/etc/crontab" }.Concat(LinuxAutostart.Files("/etc/cron.d"))) Read(file, null);
        foreach (var file in Spools.SelectMany(LinuxAutostart.Files)) Read(file, Path.GetFileName(file));
        return jobs;

        void Read(string file, string? owner)
        {
            try
            {
                if (new FileInfo(file) is not { Exists: true, Length: < 1024 * 1024 }) return;
                var text = File.ReadAllText(file);
                jobs.AddRange(CronTable.Parse(text, owner is null).DistinctBy(j => (j.Line, j.Enabled)).Select(j => new Entry(file, owner, j, CronTable.CommentOf(text, j.Line, j.Enabled))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SystemInventory.Notice?.Invoke(file, ex.Message); }
        }
    }

    private static List<string> Users()
        => OperatingSystem.IsLinux() ? Areas.People().Select(p => p.Id).Concat(LinuxAutostart.People().Where(p => p.Uid is > 0 and < 1000 && p.Name is "www-data" or "postgres" or "nginx" or "apache" or "backup").Select(p => p.Name)).Distinct().ToList()
            : Areas.People().Select(p => p.Id).ToList();

    private static bool Available => File.Exists("/usr/bin/crontab") || File.Exists("/bin/crontab");

    public static async Task<AgentActionResult> RunAsync(string op, string data, string by)
    {
        if (OperatingSystem.IsWindows()) return new(false, "Cronjobs gibt es nur unter Linux und auf dem Mac. Unter Windows sind es geplante Aufgaben.");
        if (op == "inspect") return new(true, "", JsonSerializer.Serialize(new CronDetailDto(Users(), Available), JsonSerializerOptions.Web));
        var o = JsonSerializer.Deserialize<CronOrder>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        if (op == "save")
        {
            if (o.Error() is { } bad) return new(false, bad);
            if (OperatingSystem.IsLinux() ? LinuxAutostart.People().All(p => p.Name != o.User) : !Users().Contains(o.User)) return new(false, $"Den Benutzer „{o.User}“ kennt das Gerät nicht.");
            if (o.Line is null)
            {
                if (!Available) return new(false, "Auf diesem Gerät ist cron nicht installiert.");
                var table = Path.Combine(Spools.FirstOrDefault(Directory.Exists) ?? Spools[0], o.User);
                await ChangeAsync(new(table, o.User, new("", true, "", null, "", new Dictionary<string, string>()), null), by, "vor dem Anlegen", text => CronTable.Save(text, o, false));
                return new(true, "Cronjob angelegt.");
            }
        }
        // Die Datei kommt aus der eigenen Liste, nicht aus dem Auftrag.
        var entry = Jobs().FirstOrDefault(j => j.File == o.File && j.Job.Line == o.Line && j.Job.Enabled == o.WasOn);
        if (entry is null) return new(false, "Diese Zeile hat sich inzwischen geändert. Bitte neu abfragen.");
        var system = entry.Owner is null;
        switch (op)
        {
            case "save":
                if (!system && o.User != entry.Owner) return new(false, "Der Benutzer lässt sich nur bei einem neuen Cronjob wählen.");
                await ChangeAsync(entry, by, "vor dem Ändern", text => CronTable.Save(text, o, system));
                return new(true, "Cronjob geändert.");
            case "toggle":
                await ChangeAsync(entry, by, "vor dem Umschalten", text => CronTable.Switch(text, entry.Job.Line, !entry.Job.Enabled));
                return new(true, entry.Job.Enabled ? "Cronjob ausgeschaltet. Er steht weiter in der Datei." : "Cronjob eingeschaltet.");
            case "delete":
                await ChangeAsync(entry, by, "vor dem Löschen", text => CronTable.Remove(text, entry.Job.Line, entry.Job.Enabled));
                return new(true, "Cronjob gelöscht. Die alte Fassung der Datei ist auf dem Gerät gesichert.");
            case "run":
                if (CronTable.ShellCommand(entry.Job.Command) is not { } command) return new(false, "Der Befehl bekommt seine Eingabe aus der Cron-Zeile (%), Bastion startet ihn deshalb nicht.");
                if (!OperatingSystem.IsLinux()) return new(false, "Von Hand starten geht nur unter Linux.");
                await LinuxAutostart.StartAsync(entry.Owner ?? entry.Job.User!, ["/bin/sh", "-c", command], entry.Job.Environment);
                return new(true, "Befehl gestartet. Seine Ausgabe geht dorthin, wohin er sie selbst schreibt.");
            default: return new(false, "Diese Aktion kennt der Agent nicht.");
        }
    }

    private static Task ChangeAsync(Entry entry, string by, string what, Func<string, string?> change)
        => LinuxAutostart.ChangeCronAsync(entry.File, entry.Owner, text =>
        {
            var next = change(text);
            if (next is not null && text.Length > 0) Backups.Save(Kind, by, new Saved(what, entry.File, entry.Owner, text));
            return next;
        });
}
