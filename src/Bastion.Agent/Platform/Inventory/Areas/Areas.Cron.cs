using Bastion.Agent.Actions;
using Bastion.Agent.Actions.Autostart;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

internal static partial class Areas
{
    private static List<AreaRow> Cron()
    {
        var rows = CronActions.Jobs().Select(e => CronRow(e, DateTime.Now)).ToList();
        if (!OperatingSystem.IsLinux()) return rows;
        var notes = new List<string>();
        // Timer und die Ordner cron.daily und Verwandte zeigt Bastion hier nur an.
        foreach (var t in LinuxAutostart.ReadAsync(notes).GetAwaiter().GetResult().Select(i => i.Entry).Where(i => i.Type is "timer" or "crondir"))
            rows.Add(new(("title", t.Type == "timer" ? t.Command ?? t.Name : t.Command), ("when", t.Schedule), ("next", t.Next), ("account", t.User ?? "root"), ("state", t.Failed ? "Zuletzt fehlgeschlagen" : t.Enabled ? "An" : "Aus"), ("tone", t.Failed ? "bad" : t.Enabled ? "ok" : null),
                ("source", t.Type == "timer" ? t.Name : t.Location), ("note", t.Description), ("id", t.Id), ("kind", t.Type), ("locked", t.Type == "timer" ? "Timer von systemd zeigt Bastion hier nur an. Schalten lassen sie sich unter „Autostart / Aufgaben“." : "Skripte aus diesem Ordner startet cron von selbst. Schalten lassen sie sich unter „Autostart / Aufgaben“.")));
        foreach (var note in notes) SystemInventory.Notice?.Invoke("Cronjobs und Timer", note);
        return rows;
    }

    internal static AreaRow CronRow(CronActions.Entry e, DateTime now)
        => new(("title", e.Job.Command), ("when", CronTable.Describe(e.Job.When)), ("next", e.Job.Enabled ? CronExpression.Parse(e.Job.When)?.Next(now) : null), ("account", e.Owner ?? e.Job.User), ("state", e.Job.Enabled ? "An" : "Aus"), ("tone", e.Job.Enabled ? "ok" : null),
            ("source", e.File), ("note", e.Comment), ("expr", e.Job.When), ("id", e.Job.Line), ("kind", e.Owner is null ? "system" : "user"));
}
