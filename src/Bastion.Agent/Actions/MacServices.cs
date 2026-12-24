using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Systemdienste des Macs (launchd, ab 0.56.0): alle Dienste mit einer Datei in LaunchDaemons. Was gerade läuft, sagt
/// „launchctl list“, was abgeschaltet ist, „launchctl print-disabled system“. Dienste einzelner Benutzer sind nicht dabei.
/// </summary>
public static partial class MacServices
{
    private const string Launchctl = "/bin/launchctl";
    private static readonly string[] Folders = ["/Library/LaunchDaemons", "/System/Library/LaunchDaemons"];

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._@+-]{0,199}$")] private static partial Regex LabelPattern();
    [GeneratedRegex(@"^\s*""([^""]+)""\s*=>\s*(\w+)", RegexOptions.Multiline)] private static partial Regex DisabledLine();

    /// <summary>Ein Dienst aus seiner Datei. Auto: startet mit dem System (RunAtLoad oder KeepAlive), sonst erst bei Bedarf.</summary>
    internal sealed record Job(string Label, string Path, string? Program, bool Auto, bool DisabledInFile);

    internal static Job? FromPlist(string path, IReadOnlyDictionary<string, object?>? plist)
    {
        if (plist?.GetValueOrDefault("Label") is not string label || !LabelPattern().IsMatch(label)) return null;
        var program = plist.GetValueOrDefault("Program") as string ?? (plist.GetValueOrDefault("ProgramArguments") as List<object?>)?.FirstOrDefault() as string;
        // KeepAlive mit Bedingungen (Dictionary) hängt vom Einzelfall ab und zählt nicht als Autostart.
        var auto = plist.GetValueOrDefault("RunAtLoad") is true || plist.GetValueOrDefault("KeepAlive") is true;
        return new Job(label, path, program, auto, plist.GetValueOrDefault("Disabled") is true);
    }

    /// <summary>„launchctl list“: PID (oder -), letzter Rückgabewert, Name. Enthalten sind nur geladene Dienste.</summary>
    internal static Dictionary<string, int> ParseList(string output)
    {
        var loaded = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var f = line.Trim().Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length >= 3 && (f[0] == "-" || int.TryParse(f[0], out _))) loaded[f[2]] = int.TryParse(f[0], out var pid) ? pid : 0;
        }
        return loaded;
    }

    /// <summary>„launchctl print-disabled system“: ältere Systeme schreiben true/false, neuere disabled/enabled.</summary>
    internal static Dictionary<string, bool> ParseDisabled(string output)
        => DisabledLine().Matches(output).GroupBy(m => m.Groups[1].Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Groups[2].Value is "true" or "disabled", StringComparer.Ordinal);

    internal static List<ServiceDto> Build(IEnumerable<Job> jobs, IReadOnlyDictionary<string, int> loaded, IReadOnlyDictionary<string, bool> disabled)
        => jobs.GroupBy(j => j.Label, StringComparer.Ordinal).Select(g => g.First()).Select(j =>
        {
            var pid = loaded.GetValueOrDefault(j.Label);
            var off = disabled.TryGetValue(j.Label, out var d) ? d : j.DisabledInFile;
            return new ServiceDto(j.Label, j.Program is null ? j.Label : j.Program.Split('/').Last(), pid > 0 ? "running" : "stopped",
                off ? "disabled" : j.Auto ? "auto" : "manual", pid, j.Program, ServiceRemoval.LockedFile(j.Path) is null ? true : null);
        }).OrderBy(s => s.Name.StartsWith("com.apple.", StringComparison.Ordinal)).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static List<Job> Jobs()
        => Folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*.plist"))
            .Select(f => FromPlist(f, PropertyList.ReadFile(f))).OfType<Job>().ToList();

    internal static Job? Find(string label) => Jobs().FirstOrDefault(j => j.Label == label);

    public static List<ServiceDto> List()
        => Build(Jobs(), ParseList(ServiceActions.Run(Launchctl, "list")), ParseDisabled(ServiceActions.Run(Launchctl, "print-disabled system")));

    /// <summary>
    /// Befehle nacheinander. Stoppen heißt bei launchd entladen: Nur beendet, würde ein Dienst mit KeepAlive sofort wieder starten.
    /// Entladene Dienste sind nach dem nächsten Neustart wieder da, solange sie nicht deaktiviert sind.
    /// </summary>
    internal static List<string[]> Commands(string op, string label, string path, bool isLoaded) => op switch
    {
        "start" when isLoaded => [["kickstart", $"system/{label}"]],
        "start" => [["bootstrap", "system", path], ["kickstart", $"system/{label}"]],
        "stop" => [["bootout", $"system/{label}"]],
        "restart" when isLoaded => [["kickstart", "-k", $"system/{label}"]],
        "restart" => [["bootstrap", "system", path], ["kickstart", $"system/{label}"]],
        _ => [],
    };

    public static async Task<AgentActionResult> ControlAsync(string name, string op)
    {
        if (Jobs().FirstOrDefault(j => j.Label == name) is not { } job) return new AgentActionResult(false, $"Der Dienst „{name}“ ist nicht installiert.");
        var isLoaded = ParseList(ServiceActions.Run(Launchctl, "list")).ContainsKey(name);
        if (op == "stop" && !isLoaded) return new AgentActionResult(true, $"„{name}“ ist schon gestoppt.");
        foreach (var command in Commands(op, name, job.Path, isLoaded))
        {
            var (code, output) = await ServiceActions.ExecuteAsync(Launchctl, command);
            if (code != 0) return new AgentActionResult(false, $"{Verb(op)} von „{name}“ fehlgeschlagen: {Explain(code, output)}");
        }
        return new AgentActionResult(true, op switch { "start" => $"„{name}“ gestartet.", "stop" => $"„{name}“ gestoppt.", _ => $"„{name}“ neu gestartet." });
    }

    public static async Task<AgentActionResult> StartTypeAsync(string name, string type)
    {
        if (type is not ("auto" or "disabled")) return new AgentActionResult(false, "Diesen Starttyp gibt es hier nicht.");
        if (!LabelPattern().IsMatch(name)) return new AgentActionResult(false, "Ungültiger Dienstname.");
        var (code, output) = await ServiceActions.ExecuteAsync(Launchctl, [type == "auto" ? "enable" : "disable", $"system/{name}"]);
        return code != 0 ? new AgentActionResult(false, $"Starttyp von „{name}“ nicht geändert: {Explain(code, output)}")
            : new AgentActionResult(true, type == "auto" ? $"„{name}“ ist aktiviert und startet, wie der Dienst es vorsieht." : $"„{name}“ ist deaktiviert und startet nach dem nächsten Neustart nicht mehr.");
    }

    private static string Verb(string op) => op switch { "start" => "Starten", "stop" => "Stoppen", _ => "Neustart" };

    /// <summary>Den Systemschutz von macOS (SIP) kann auch der Agent nicht umgehen.</summary>
    internal static string Explain(int code, string output)
        => code == 150 || output.Contains("System Integrity Protection", StringComparison.OrdinalIgnoreCase)
            ? "macOS schützt diesen Dienst (System Integrity Protection)."
            : output.Length == 0 ? $"launchctl meldet {code}." : output.Length > 300 ? output[..300] : output;
}
