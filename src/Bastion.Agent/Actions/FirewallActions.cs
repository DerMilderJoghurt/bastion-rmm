using System.Net;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Neue oder geänderte Regel aus dem Dialog, geprüft.</summary>
/// <param name="Scopes">Profile oder Zonen, leer = alle.</param>
/// <param name="Protocol">TCP, UDP, ICMPv4, ICMPv6 oder null für jedes.</param>
/// <param name="Port">Eingehend der Port am Gerät, ausgehend der Port der Gegenstelle.</param>
internal sealed record FirewallRuleInput(string Name, bool In, bool Allow, IReadOnlyList<string> Scopes, string? Protocol, IReadOnlyList<string> Port, string? Program, IReadOnlyList<string> Remote);

/// <summary>Eine Firewall des Betriebssystems.</summary>
internal interface IFirewall
{
    string Kind { get; }
    FirewallDto Read();
    Task SwitchAsync(FirewallProfileDto profile, bool on);
    Task EnableRuleAsync(FirewallRuleDto rule, bool on);
    Task AddAsync(FirewallRuleInput rule, FirewallDto state);
    Task EditAsync(FirewallRuleDto old, FirewallRuleInput rule);
    Task DeleteAsync(FirewallRuleDto rule);
    /// <summary>Merkt sich den Stand vor einer Änderung und gibt zurück, was ihn wiederherstellt.</summary>
    Task<Func<Task>> BackupAsync();
}

/// <summary>
/// Firewall ansehen und ändern (ab 0.66.0). Nach jeder Änderung baut der Agent eine neue Verbindung zum Server auf. Gelingt das nicht mehr,
/// nimmt er die Änderung zurück, denn sonst wäre das Gerät nicht mehr erreichbar.
/// </summary>
public sealed class FirewallActions(AgentTrial server, ILogger<FirewallActions> logger)
{
    private static readonly TimeSpan ProbeLimit = TimeSpan.FromSeconds(12);
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Firewall dieses Geräts, null = keine erkannt.</summary>
    public static string? Kind() => Current()?.Kind;

    private static IFirewall? Current()
        => OperatingSystem.IsWindows() ? new WindowsFirewall()
            : OperatingSystem.IsMacOS() ? MacFirewall.Exists ? new MacFirewall() : null
            : !OperatingSystem.IsLinux() ? null
            : FirewalldFirewall.Exists && (!UfwFirewall.Exists || FirewalldFirewall.Running()) ? new FirewalldFirewall()
            : UfwFirewall.Exists ? new UfwFirewall() : null;

    public static AgentActionResult List()
        => Current() is { } firewall ? Result(firewall.Read(), "") : new AgentActionResult(false, "Auf diesem Gerät gibt es keine Firewall, die Bastion kennt.");

    private static AgentActionResult Result(FirewallDto state, string message)
        => new(true, message.Length > 0 ? message : $"{state.Rules.Count} Regeln", state.Pack());

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Current() is not { } firewall) return new AgentActionResult(false, "Auf diesem Gerät gibt es keine Firewall, die Bastion kennt.");
        if (!await _one.WaitAsync(TimeSpan.FromSeconds(1))) return new AgentActionResult(false, "An der Firewall läuft gerade schon eine Änderung.");
        try { return await ChangeAsync(firewall, args, () => server.ConnectAsync(ProbeLimit), logger); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new AgentActionResult(false, ex.Message);
        }
        finally { _one.Release(); }
    }

    /// <param name="probe">Baut eine neue Verbindung zum Server auf; null = gelungen, sonst der Grund.</param>
    internal static async Task<AgentActionResult> ChangeAsync(IFirewall firewall, IReadOnlyDictionary<string, string> args, Func<Task<string?>> probe, ILogger logger)
    {
        var state = firewall.Read();
        var (change, done) = Prepare(firewall, state, args);
        if (await probe() is { } before)
            throw new InvalidOperationException($"Nichts geändert: Eine neue Verbindung zum Server gelingt schon jetzt nicht ({before}), Bastion könnte also nicht prüfen, ob das Gerät danach erreichbar bleibt.");
        var restore = await firewall.BackupAsync();
        string? problem;
        try
        {
            await change();
            problem = await probe();
        }
        catch
        {
            // Vielleicht ist schon ein Teil geändert.
            await restore();
            throw;
        }
        if (problem is not null)
        {
            await restore();
            logger.LogWarning("Firewall: Änderung zurückgenommen, der Server war danach nicht erreichbar ({Problem})", problem);
            throw new InvalidOperationException("Zurückgenommen: Damit hätte der Agent den Server nicht mehr erreicht und das Gerät wäre in Bastion offline gegangen.");
        }
        logger.LogInformation("Firewall: {Change}", done);
        return Result(firewall.Read(), done);
    }

    private static (Func<Task> Change, string Done) Prepare(IFirewall firewall, FirewallDto state, IReadOnlyDictionary<string, string> args)
    {
        string Arg(string key) => args.TryGetValue(key, out var v) ? v?.Trim() ?? "" : "";
        FirewallRuleDto Rule()
        {
            var rule = state.Rules.FirstOrDefault(r => r.Id == Arg("id")) ?? throw new InvalidOperationException("Diese Regel gibt es am Gerät nicht mehr. Bitte neu abfragen.");
            if (rule.Policy is not null) throw new InvalidOperationException("Diese Regel kommt aus einer Richtlinie und lässt sich nur dort ändern.");
            if (rule.Locked) throw new InvalidOperationException("Diese Regel lässt sich hier nicht ändern.");
            return rule;
        }
        var on = Arg("on") == "1";
        switch (Arg("op"))
        {
            case "profile":
                var profile = state.Profiles.FirstOrDefault(p => p.Key == Arg("profile")) ?? throw new ArgumentException("Dieses Profil gibt es nicht.");
                if (profile.Policy is not null) throw new InvalidOperationException("Den Zustand gibt eine Richtlinie vor, hier lässt er sich nicht ändern.");
                return (() => firewall.SwitchAsync(profile, on), on ? "Firewall eingeschaltet." : "Firewall ausgeschaltet.");
            case "rule":
                var rule = Rule();
                return (() => firewall.EnableRuleAsync(rule, on), $"Regel „{rule.Name}“ {(on ? "eingeschaltet" : "ausgeschaltet")}.");
            case "delete":
                var old = Rule();
                if (old.Builtin) throw new InvalidOperationException("Mitgelieferte Regeln lassen sich nur ausschalten, nicht löschen.");
                return (() => firewall.DeleteAsync(old), $"Regel „{old.Name}“ gelöscht.");
            case "add":
                var added = Input(args, state);
                return (() => firewall.AddAsync(added, state), $"Regel „{added.Name}“ angelegt.");
            case "edit":
                var before = Rule();
                var input = Input(args, state, before);
                return (() => firewall.EditAsync(before, input), $"Regel „{input.Name}“ geändert.");
            default:
                throw new ArgumentException("Unbekannte Aktion.");
        }
    }

    /// <summary>Was in einer schon vorhandenen Regel steht, darf so bleiben, auch wenn es sich hier nicht neu eingeben ließe.</summary>
    internal static FirewallRuleInput Input(IReadOnlyDictionary<string, string> args, FirewallDto state, FirewallRuleDto? old = null)
    {
        string Arg(string key, int max)
        {
            var value = args.TryGetValue(key, out var v) ? v?.Trim() ?? "" : "";
            if (value.Length > max || value.Any(char.IsControl)) throw new ArgumentException("Eine Angabe ist zu lang oder enthält ungültige Zeichen.");
            return value;
        }
        List<string> Items(string text) => text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var windows = state.Kind == "windows";
        var name = Arg("name", 200);
        var program = Arg("program", 400).Trim('"');
        if (state.Kind == "mac") name = Path.GetFileName(program);
        if (windows && (name.Length == 0 || name.Contains('|') || name.Equals("all", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Bitte einen Namen ohne | eingeben.");
        var isIn = Arg("dir", 3) switch { "in" => true, "out" => false, _ => throw new ArgumentException("Richtung fehlt.") };
        var allow = Arg("action", 5) switch { "allow" => true, "block" => false, _ => throw new ArgumentException("Aktion fehlt.") };
        var scopes = Items(Arg("scopes", 200));
        if (scopes.Any(s => state.Scopes?.Contains(s) != true)) throw new ArgumentException("Dieses Profil gibt es nicht.");
        if (scopes.Count == state.Scopes?.Count) scopes = [];

        var given = Arg("protocol", 20);
        string[] known = windows ? ["TCP", "UDP", "ICMPv4", "ICMPv6"] : ["TCP", "UDP"];
        var protocol = given.Length == 0 ? null : known.FirstOrDefault(p => p.Equals(given, StringComparison.OrdinalIgnoreCase))
            ?? (given == old?.Protocol ? given : throw new ArgumentException("Dieses Protokoll geht hier nicht."));
        var portText = Arg("port", 1000);
        var ports = Items(portText);
        if (ports.Count > 0 && portText != ((isIn ? old?.LocalPort : old?.RemotePort) ?? ""))
        {
            if (protocol is not ("TCP" or "UDP")) throw new ArgumentException("Ein Port braucht das Protokoll TCP oder UDP.");
            if (ports.FirstOrDefault(p => !IsPort(p)) is { } bad) throw new ArgumentException($"„{bad}“ ist kein Port zwischen 1 und 65535.");
        }
        if (program.Length > 0 && program != old?.Program)
        {
            if (windows ? program.IndexOfAny(['|', '"', '*', '?', '<', '>']) >= 0 || !(program.Length > 3 && (program[1] == ':' && program[2] == '\\' || program[0] == '%')) : !Path.IsPathFullyQualified(program))
                throw new ArgumentException("Bitte den ganzen Pfad des Programms angeben.");
        }
        var remoteText = Arg("remote", 2000);
        var remote = Items(remoteText);
        if (remoteText != (old?.Remote ?? "") && remote.FirstOrDefault(r => !IsRemote(r, windows)) is { } wrong)
            throw new ArgumentException($"„{wrong}“ ist keine Adresse. Möglich sind zum Beispiel 192.0.2.10 oder 192.0.2.0/24.");
        return new FirewallRuleInput(name, isIn, allow, scopes, protocol, ports, program.Length > 0 ? program : null, remote);
    }

    internal static bool IsPort(string text)
    {
        var ends = text.Split('-');
        return ends.Length <= 2 && ends.All(e => e.Length is > 0 and <= 5 && e.All(char.IsAsciiDigit) && int.Parse(e) is >= 1 and <= 65535) && (ends.Length == 1 || int.Parse(ends[0]) < int.Parse(ends[1]));
    }

    private static readonly string[] Groups = ["LocalSubnet", "DNS", "DHCP", "WINS", "DefaultGateway", "Internet", "Intranet"];

    internal static bool IsRemote(string text, bool windows)
    {
        if (windows && Groups.Contains(text, StringComparer.OrdinalIgnoreCase)) return true;
        if (windows && text.Split('-') is [var first, var last]) return IsAddress(first) && IsAddress(last);
        return text.Split('/') switch
        {
            [var address] => IsAddress(address),
            [var address, var bits] => IsAddress(address) && bits.Length <= 3 && bits.Length > 0 && bits.All(char.IsAsciiDigit)
                && int.Parse(bits) <= (IPAddress.Parse(address).AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128),
            _ => false,
        };
        // IPAddress nimmt auch „80“ oder „1.2“ an.
        static bool IsAddress(string a) => IPAddress.TryParse(a, out var ip) && (a.Contains(':') || a.Count(c => c == '.') == 3) && !a.Contains('%') && ip is not null;
    }

    /// <summary>Führt ein Programm des Systems aus und meldet dessen Fehlertext.</summary>
    internal static async Task<string> RunAsync(string file, params string[] args)
    {
        var (code, output) = await ServiceActions.ExecuteAsync(file, args);
        if (code != 0) throw new InvalidOperationException($"{Path.GetFileName(file)}: {(output.Length > 300 ? output[..300] : output)}");
        return output;
    }
}
