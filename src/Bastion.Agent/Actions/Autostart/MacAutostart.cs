using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>
/// Mac: LaunchDaemons und LaunchAgents, die nicht zu macOS gehören. Anmeldeobjekte aus den Systemeinstellungen gibt macOS nur dem
/// angemeldeten Benutzer preis, sie fehlen hier.
/// </summary>
internal static partial class MacAutostart
{
    private const string Launchctl = "/bin/launchctl", Overrides = "/private/var/db/com.apple.xpc.launchd";
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._@+ -]{0,199}$")] private static partial Regex LabelPattern();
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]{0,63}$")] private static partial Regex UserName();
    private static readonly string[] Protected = ["de.bastion-rmm.agent"];

    private sealed record Person(string Name, int Uid);

    public static List<AutostartItem> Read(List<string> notes)
    {
        var items = new List<AutostartItem>();
        var loaded = MacServices.ParseList(ServiceActions.Run(Launchctl, "list"));
        var off = Disabled("disabled.plist");
        foreach (var file in Files("/Library/LaunchDaemons"))
            if (Entry(file, "daemon", null) is { } e) items.Add(Daemon(e, file, loaded, off));

        // LaunchAgents laufen in der Sitzung eines Benutzers, geschaltet wird deshalb bei dem, der gerade am Bildschirm sitzt.
        var console = Console();
        foreach (var file in Files("/Library/LaunchAgents")) Agent(file, null, console);
        foreach (var home in Directory.Exists("/Users") ? Directory.GetDirectories("/Users") : [])
            if (Path.GetFileName(home) is var name && UserName().IsMatch(name) && Uid(name) is { } uid)
                foreach (var file in Files(Path.Combine(home, "Library/LaunchAgents"))) Agent(file, name, new Person(name, uid), uid == console?.Uid);
        return items;

        void Agent(string file, string? user, Person? person, bool present = true)
        {
            if (Entry(file, "agent", user) is not { } e) return;
            var label = Label(e);
            var disabled = person is not null && Disabled($"disabled.{person.Uid}.plist").TryGetValue(label, out var d) ? d : !e.Enabled;
            e = e with { Enabled = !disabled, Note = person is null || !present ? "Lässt sich nur ändern, solange der Benutzer am Mac angemeldet ist." : null };
            items.Add(person is null || !present ? new(e) : new(e,
                on => FirewallActions.RunAsync(Launchctl, on ? "enable" : "disable", $"gui/{person.Uid}/{label}"),
                disabled ? null : () => FirewallActions.RunAsync(Launchctl, "kickstart", $"gui/{person.Uid}/{label}"),
                // Ob er in der Sitzung geladen ist, sagt launchctl nur dort. Ein Fehler beim Beenden heißt: nicht geladen.
                async () =>
                {
                    try { await FirewallActions.RunAsync(Launchctl, "bootout", $"gui/{person.Uid}/{label}"); } catch (InvalidOperationException) { }
                    await DeleteAsync(file, null, false, user);
                }));
        }
    }

    private static AutostartItem Daemon(AutostartEntryDto e, string file, Dictionary<string, int> loaded, Dictionary<string, bool> off)
    {
        var label = Label(e);
        var on = off.TryGetValue(label, out var disabled) ? !disabled : e.Enabled;
        e = e with { Enabled = on, Running = loaded.GetValueOrDefault(label) > 0 };
        if (Protected.Contains(label)) return new(e with { Note = "Der Bastion-Agent selbst ist geschützt." });
        var plan = ReadPlan(file, label);
        if (plan is not null) e = e with { Name = plan.Name, Command = AutostartActions.Text(plan.Command) };
        return new(e, value => FirewallActions.RunAsync(Launchctl, value ? "enable" : "disable", $"system/{label}"), !on ? null : async () =>
        {
            foreach (var command in MacServices.Commands("start", label, file, loaded.ContainsKey(label))) await FirewallActions.RunAsync(Launchctl, command);
        }, () => DeleteAsync(file, $"system/{label}", loaded.ContainsKey(label), null), plan is null ? null : () => Task.FromResult(plan), plan is null ? null : next => EditAsync(file, label, plan, next, loaded.ContainsKey(label), on));
    }

    private static string Label(AutostartEntryDto e) => e.Name;

    private static AutostartEntryDto? Entry(string file, string type, string? user)
        => new FileInfo(file).LinkTarget is null ? FromPlist(file, PropertyList.ReadFile(file), type, user) : null;

    internal static AutostartEntryDto? FromPlist(string file, IReadOnlyDictionary<string, object?>? plist, string type, string? user)
    {
        if (plist?.GetValueOrDefault("Label") is not string label || !LabelPattern().IsMatch(label)) return null;
        var arguments = (plist.GetValueOrDefault("ProgramArguments") as List<object?>)?.OfType<string>().ToList() ?? [];
        var command = plist.GetValueOrDefault("Program") is string program ? string.Join(' ', [program, .. arguments.Skip(1)]) : string.Join(' ', arguments);
        var (task, schedule) = Schedule(plist, type);
        return new($"{type}|{file}", task, type, label, plist.GetValueOrDefault("Disabled") is not true, AutostartActions.Text(command), user ?? (type == "daemon" ? plist.GetValueOrDefault("UserName") as string ?? "root" : null),
            AutostartActions.Text(file), schedule);
    }

    private static readonly string[] Days = ["So", "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    internal static (bool Task, string Text) Schedule(IReadOnlyDictionary<string, object?> plist, string type)
    {
        var parts = new List<string>();
        if (plist.GetValueOrDefault("StartInterval") is long seconds and > 0) parts.Add($"Alle {TaskXml.Duration($"PT{seconds}S")}");
        var calendar = plist.GetValueOrDefault("StartCalendarInterval") switch { List<object?> l => l.OfType<Dictionary<string, object?>>(), Dictionary<string, object?> d => [d], _ => [] };
        foreach (var c in calendar.Take(4))
        {
            long? N(string key) => c.GetValueOrDefault(key) is long n ? n : null;
            var time = N("Hour") is { } h ? $"um {h:00}:{N("Minute") ?? 0:00}" : N("Minute") is { } m ? $"Minute {m}" : "";
            parts.Add((N("Month") is { } month ? $"Jährlich am {N("Day") ?? 1}.{month}. " : N("Day") is { } day ? $"Monatlich am {day}. " : N("Weekday") is { } w and >= 0 and <= 7 ? $"Wöchentlich: {Days[w]} " : N("Hour") is not null ? "Täglich " : "Stündlich, ") + time);
        }
        var task = parts.Count > 0;
        if (plist.GetValueOrDefault("KeepAlive") is true) parts.Add("Läuft dauernd");
        else if (plist.GetValueOrDefault("RunAtLoad") is true) parts.Add(type == "daemon" ? "Beim Start des Geräts" : "Bei der Anmeldung");
        if (plist.ContainsKey("WatchPaths") || plist.ContainsKey("QueueDirectories")) parts.Add("Wenn sich eine Datei ändert");
        return (task, parts.Count > 0 ? string.Join("; ", parts).Trim() : "Bei Bedarf");
    }

    private static string[] Files(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.plist") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static Dictionary<string, bool> Disabled(string file)
        => PropertyList.ReadFile(Path.Combine(Overrides, file))?.Where(p => p.Value is bool).ToDictionary(p => p.Key, p => (bool)p.Value!, StringComparer.Ordinal) ?? [];

    private static Person? Console()
    {
        var name = HardwareCollector.Run("/usr/bin/stat", "-f", "%Su", "/dev/console")?.Trim();
        return name is { Length: > 0 } and not "root" && UserName().IsMatch(name) && Uid(name) is { } uid ? new(name, uid) : null;
    }

    private static int? Uid(string name) => int.TryParse(HardwareCollector.Run("/usr/bin/id", "-u", name)?.Trim(), out var uid) && uid >= 500 ? uid : null;
}
