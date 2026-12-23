using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>Anlegen, Bearbeiten und Löschen (ab 0.72.0). Neue Aufgaben werden LaunchDaemons. Bearbeiten lassen sich die, die Bastion angelegt hat.</summary>
internal static partial class MacAutostart
{
    private const string Folder = "/Library/LaunchDaemons", Prefix = "de.bastion-rmm.task.", Marker = "<!--Angelegt mit Bastion RMM ";

    internal static string Plist(TaskPlanDto plan, string label)
    {
        static XElement Key(string name) => new("key", name);
        static XElement Text(string value) => new("string", value);
        var dict = new XElement("dict", Key("Label"), Text(label), Key("ProgramArguments"), new XElement("array", Text("/bin/sh"), Text("-c"), Text(plan.Command!)));
        if (plan.User != TaskUsers.System) dict.Add(Key("UserName"), Text(plan.User));
        var parts = plan.Time?.Split(':').Select(int.Parse).ToArray() ?? [0, 0];
        XElement At(string? key = null, int value = 0)
        {
            var at = new XElement("dict", Key("Hour"), new XElement("integer", parts[0]), Key("Minute"), new XElement("integer", parts[1]));
            if (key is not null) at.Add(Key(key), new XElement("integer", value));
            return at;
        }
        switch (plan.Kind)
        {
            case TaskKinds.Boot: dict.Add(Key("RunAtLoad"), new XElement("true")); break;
            case TaskKinds.Interval: dict.Add(Key("StartInterval"), new XElement("integer", plan.Minutes * 60)); break;
            case TaskKinds.Daily: dict.Add(Key("StartCalendarInterval"), At()); break;
            case TaskKinds.Weekly: dict.Add(Key("StartCalendarInterval"), new XElement("array", plan.Weekdays!.Select(d => At("Weekday", d)))); break;
            case TaskKinds.Monthly: dict.Add(Key("StartCalendarInterval"), new XElement("array", plan.Days!.Select(d => At("Day", d)))); break;
            default: throw new InvalidOperationException("Diesen Zeitplan gibt es auf dem Mac nicht.");
        }
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n{Marker}{LinuxAutostart.Encode(plan)} -->\n{new XElement("plist", new XAttribute("version", "1.0"), dict)}\n".Replace("\r\n", "\n");
    }

    private static TaskPlanDto? ReadPlan(string file, string label)
    {
        if (!label.StartsWith(Prefix, StringComparison.Ordinal) || file != $"{Folder}/{label}.plist") return null;
        try { return LinuxAutostart.Decode(File.ReadAllText(file), Marker, plan => Plist(plan, label)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static async Task CreateAsync(TaskPlanDto plan)
    {
        CheckUser(plan.User);
        var label = Prefix + AutostartActions.Slug(plan.Name);
        var file = $"{Folder}/{label}.plist";
        if (File.Exists(file)) throw new InvalidOperationException($"Eine Aufgabe mit dem Namen „{plan.Name}“ gibt es schon.");
        try
        {
            Write(file, Plist(plan, label));
            await FirewallActions.RunAsync(Launchctl, "enable", $"system/{label}");
            await FirewallActions.RunAsync(Launchctl, "bootstrap", "system", file);
        }
        catch { File.Delete(file); throw; }
    }

    private static async Task EditAsync(string file, string label, TaskPlanDto old, TaskPlanDto plan, bool loaded, bool on)
    {
        var next = plan with { Name = old.Name, Command = plan.Command ?? old.Command, User = plan.User == TaskUsers.Keep ? old.User : plan.User };
        if (next.Kind == TaskKinds.Keep) next = next with { Kind = old.Kind, Time = old.Time, Minutes = old.Minutes, Weekdays = old.Weekdays, Days = old.Days };
        CheckUser(next.User);
        var text = Plist(next, label);
        if (loaded) await FirewallActions.RunAsync(Launchctl, "bootout", $"system/{label}");
        Write(file, text);
        if (on) await FirewallActions.RunAsync(Launchctl, "bootstrap", "system", file);
    }

    private static void CheckUser(string user)
    {
        if (user != TaskUsers.System && (!UserName().IsMatch(user) || Uid(user) is null)) throw new InvalidOperationException($"Den Benutzer „{user}“ kennt das Gerät nicht.");
    }

    /// <summary>launchd lehnt Dateien ab, die andere ändern dürfen.</summary>
    private static void Write(string file, string text)
    {
        if (OperatingSystem.IsWindows()) return;
        var next = $"{file}.bastion";
        File.WriteAllText(next, text);
        File.SetUnixFileMode(next, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        File.Move(next, file, overwrite: true);
    }

    /// <summary>Beenden, falls geladen, und die Datei entfernen. Dateien eines Benutzers löscht er selbst, damit eine Umleitung nicht woandershin führt.</summary>
    private static async Task DeleteAsync(string file, string? target, bool loaded, string? user)
    {
        if (target is not null && loaded) await FirewallActions.RunAsync(Launchctl, "bootout", target);
        if (user is null) File.Delete(file);
        else await FirewallActions.RunAsync("/usr/bin/sudo", "-n", "-u", user, "/bin/rm", "--", file);
    }
}
