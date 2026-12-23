using System.Text;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>ufw unter Debian und Ubuntu. Regeln lassen sich dort nur anlegen und löschen, nicht aus- und einschalten.</summary>
internal sealed class UfwFirewall : IFirewall
{
    private const string Command = "/usr/sbin/ufw";
    public static bool Exists => File.Exists(Command);
    public string Kind => "ufw";

    public FirewallDto Read()
        => Parse(File.ReadAllText("/etc/ufw/ufw.conf"), File.ReadAllText("/etc/default/ufw"), FirewallActions.RunAsync("env", "LC_ALL=C", Command, "show", "added").GetAwaiter().GetResult());

    internal static FirewallDto Parse(string conf, string defaults, string added)
    {
        string? Value(string text, string key) => Regex.Match(text, $"^\\s*{key}\\s*=\\s*\"?([A-Za-z]+)", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
        var profile = new FirewallProfileDto("all", Value(conf, "ENABLED") == "yes", Value(defaults, "DEFAULT_INPUT_POLICY") == "accept" ? "allow" : "block",
            Value(defaults, "DEFAULT_OUTPUT_POLICY") is null or "accept" ? "allow" : "block", Active: true);
        return new FirewallDto("ufw", [profile], added.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("ufw ", StringComparison.Ordinal)).Select(l => Rule(l[4..])).ToList());
    }

    /// <summary>Zerlegt „allow from 192.0.2.0/24 to any port 5432 proto tcp comment 'Name'“ und die Kurzform „allow 22/tcp“.</summary>
    internal static FirewallRuleDto Rule(string text)
    {
        var words = Words(text);
        var at = 0;
        string? Next() => at < words.Count ? words[at++] : null;
        var route = words.Count > 0 && words[0] == "route";
        if (route) at++;
        var action = Next() ?? "";
        var isIn = true;
        string? comment = null, protocol = null, to = null, from = null, toPort = null, fromPort = null, device = null, app = null, simple = null;
        var side = "to";
        while (Next() is { } word)
        {
            switch (word)
            {
                case "in": break;
                case "out": isIn = route; break;
                case "log" or "log-all": break;
                case "on": device = Next(); break;
                case "proto": protocol = Next(); break;
                case "comment": comment = Next(); break;
                case "to": to = Next(); side = "to"; break;
                case "from": from = Next(); side = "from"; break;
                case "port": if (side == "to") toPort = Next(); else fromPort = Next(); break;
                case "app": app = Next(); break;
                default: simple = word; break;
            }
        }
        if (simple is not null)
        {
            if (char.IsAsciiDigit(simple[0])) { var parts = simple.Split('/'); toPort = parts[0]; protocol = parts.ElementAtOrDefault(1) ?? protocol; }
            else app = simple;
        }
        static string? Address(string? a) => a is null or "any" ? null : a;
        static string? Ports(string? p) => p?.Replace(':', '-').Replace(",", ", ");
        string?[] extra =
        [
            app is null ? null : $"Dienst {app}", device is null ? null : $"Netzwerkkarte {device}", action == "limit" ? "begrenzt häufige Verbindungen" : null,
            route ? "Weiterleitung" : null, Address(isIn ? to : from) is { } own ? $"Adresse am Gerät {own}" : null,
        ];
        return new FirewallRuleDto(text, comment ?? app ?? text, isIn, action is "allow" or "limit", true, null, protocol?.ToUpperInvariant(),
            Ports(isIn ? toPort : fromPort), Ports(isIn ? fromPort : toPort), Address(isIn ? from : to), Locked: route,
            Extra: string.Join(", ", extra.OfType<string>()) is { Length: > 0 } more ? more : null);
    }

    /// <summary>Wörter einer Zeile, einfache Anführungszeichen halten Leerzeichen zusammen.</summary>
    internal static List<string> Words(string text)
        => Regex.Matches(text, "'([^']*)'|(\\S+)").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToList();

    internal static string[] AddArguments(FirewallRuleInput rule)
    {
        if (rule.Program is not null) throw new ArgumentException("ufw kennt keine Regeln für einzelne Programme.");
        if (rule.Remote.Count > 1) throw new ArgumentException("Bei ufw geht nur eine Gegenstelle je Regel.");
        var remote = rule.Remote.FirstOrDefault() ?? "any";
        List<string> args = [rule.Allow ? "allow" : "deny", rule.In ? "in" : "out"];
        if (rule.Protocol is { } protocol) args.AddRange(["proto", protocol.ToLowerInvariant()]);
        args.AddRange(rule.In ? ["from", remote, "to", "any"] : ["from", "any", "to", remote]);
        if (rule.Port.Count > 0) args.AddRange(["port", string.Join(',', rule.Port).Replace('-', ':')]);
        if (rule.Protocol is null && remote == "any") throw new ArgumentException("Bitte ein Protokoll mit Port oder eine Gegenstelle angeben.");
        // ufw lehnt einfache Anführungszeichen im Kommentar ab.
        if (rule.Name.Replace("'", "") is { Length: > 0 } name) args.AddRange(["comment", name]);
        return [.. args];
    }

    /// <summary>Zum Löschen will ufw dieselbe Regel ohne Kommentar.</summary>
    internal static string[] DeleteArguments(string id)
    {
        var words = Words(id);
        var comment = words.LastIndexOf("comment");
        return ["--force", "delete", .. comment > 0 && comment == words.Count - 2 ? words.Take(comment) : words];
    }

    public Task SwitchAsync(FirewallProfileDto profile, bool on) => FirewallActions.RunAsync(Command, on ? ["--force", "enable"] : ["disable"]);
    public Task EnableRuleAsync(FirewallRuleDto rule, bool on) => throw new InvalidOperationException("ufw kann Regeln nur löschen, nicht ausschalten.");
    public Task EditAsync(FirewallRuleDto old, FirewallRuleInput rule) => throw new InvalidOperationException("Lege bei ufw eine neue Regel an und lösche die alte.");
    public Task AddAsync(FirewallRuleInput rule, FirewallDto state) => FirewallActions.RunAsync(Command, AddArguments(rule));
    public Task DeleteAsync(FirewallRuleDto rule) => FirewallActions.RunAsync(Command, DeleteArguments(rule.Id));

    public Task<Func<Task>> BackupAsync()
    {
        var files = new[] { "/etc/ufw/ufw.conf", "/etc/ufw/user.rules", "/etc/ufw/user6.rules" }.Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
        var on = Read().Profiles[0].Enabled;
        return Task.FromResult<Func<Task>>(async () =>
        {
            // Erst ausschalten: Dann ist die Leitung frei, auch wenn danach etwas schiefgeht.
            await FirewallActions.RunAsync(Command, "disable");
            foreach (var (file, content) in files) File.WriteAllBytes(file, content);
            if (on) await FirewallActions.RunAsync(Command, "--force", "enable");
        });
    }
}

/// <summary>firewalld unter Fedora, Red Hat und openSUSE. Statt Profilen hat es Zonen, dort steht nur, was eingehend erlaubt oder gesperrt ist.</summary>
internal sealed class FirewalldFirewall : IFirewall
{
    private const string Command = "/usr/bin/firewall-cmd", Offline = "/usr/bin/firewall-offline-cmd";
    public static bool Exists => File.Exists(Command);
    public string Kind => "firewalld";
    public static bool Running() => ServiceActions.ExecuteAsync(Command, ["--state"]).GetAwaiter().GetResult().Code == 0;

    public FirewallDto Read()
    {
        static string Run(string file, string option) => FirewallActions.RunAsync(file, option).GetAwaiter().GetResult();
        var on = Running();
        var tool = on ? Command : Offline;
        return Parse(on, Run(tool, "--list-all-zones"), Run(tool, "--get-default-zone").Trim());
    }

    /// <param name="list">Ausgabe von --list-all-zones: je Zone eine Zeile „public (default, active)“ und eingerückte Zeilen „ports: 80/tcp“.</param>
    internal static FirewallDto Parse(bool on, string list, string defaultZone)
    {
        var rules = new List<FirewallRuleDto>();
        var zones = new List<string>();
        string? zone = null, inbound = null, key = null;
        foreach (var line in list.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.Length == 0) continue;
            if (!char.IsWhiteSpace(line[0]))
            {
                var name = line.Split(' ')[0];
                zone = name == defaultZone || line.Contains("active") && !line.Contains("inactive") ? name : null;
                if (zone is not null) zones.Add(zone);
                continue;
            }
            if (zone is null) continue;
            var text = line.Trim();
            if (text.StartsWith("rule ", StringComparison.Ordinal) && key == "rich rules") { rules.Add(Rich(zone, text)); continue; }
            var colon = text.IndexOf(':');
            if (colon < 0) continue;
            key = text[..colon];
            var values = text[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (key == "target" && zone == defaultZone) inbound = values.FirstOrDefault() == "ACCEPT" ? "allow" : "block";
            else if (key == "services") rules.AddRange(values.Select(v => new FirewallRuleDto($"{zone}|service|{v}", v, true, true, true, [zone], Extra: $"Dienst {v}")));
            else if (key == "ports") rules.AddRange(values.Select(v => v.Split('/')).Where(v => v.Length == 2)
                .Select(v => new FirewallRuleDto($"{zone}|port|{v[0]}/{v[1]}", $"{v[0]}/{v[1]}", true, true, true, [zone], v[1].ToUpperInvariant(), v[0])));
        }
        return new FirewallDto("firewalld", [new FirewallProfileDto("all", on, inbound ?? "block", "allow", Active: true)], rules, zones);
    }

    private static FirewallRuleDto Rich(string zone, string text)
    {
        string? Get(string pattern) => Regex.Match(text, pattern) is { Success: true } m ? m.Groups[1].Value : null;
        var service = Get("service name=\"([^\"]+)\"");
        return new FirewallRuleDto($"{zone}|rich|{text}", service ?? Get("port port=\"([^\"]+)\"") ?? "Eigene Regel", true, Regex.IsMatch(text, @"\baccept\b"), true, [zone],
            Get("protocol=\"(tcp|udp)\"")?.ToUpperInvariant(), Get("(?<!-)port port=\"([^\"]+)\""), Remote: Get("source (?:NOT )?address=\"([^\"]+)\""), Extra: text);
    }

    /// <summary>Optionen zum Anlegen, je Port eine. Mit Gegenstelle oder zum Sperren braucht es die ausführliche Form.</summary>
    internal static List<string> AddOptions(FirewallRuleInput rule)
    {
        if (!rule.In) throw new ArgumentException("firewalld kennt hier nur eingehende Regeln.");
        if (rule.Program is not null) throw new ArgumentException("firewalld kennt keine Regeln für einzelne Programme.");
        if (rule.Remote.Count > 1) throw new ArgumentException("Bei firewalld geht nur eine Gegenstelle je Regel.");
        var remote = rule.Remote.FirstOrDefault();
        if (rule.Port.Count == 0 && remote is null) throw new ArgumentException("Bitte einen Port oder eine Gegenstelle angeben.");
        var protocol = rule.Protocol?.ToLowerInvariant();
        if (rule.Allow && remote is null) return rule.Port.Select(p => $"--add-port={p}/{protocol}").ToList();
        var start = new StringBuilder("rule");
        if (remote is not null) start.Append($" family=\"{(remote.Contains(':') ? "ipv6" : "ipv4")}\" source address=\"{remote}\"");
        var end = rule.Allow ? " accept" : " drop";
        if (rule.Port.Count == 0) return [$"--add-rich-rule={start}{(protocol is null ? "" : $" protocol value=\"{protocol}\"")}{end}"];
        return rule.Port.Select(p => $"--add-rich-rule={start} port port=\"{p}\" protocol=\"{protocol}\"{end}").ToList();
    }

    /// <summary>Gilt sofort und nach einem Neustart.</summary>
    private static async Task BothAsync(string zone, string option)
    {
        if (!Running()) { await FirewallActions.RunAsync(Offline, $"--zone={zone}", option); return; }
        await FirewallActions.RunAsync(Command, "--permanent", $"--zone={zone}", option);
        await FirewallActions.RunAsync(Command, $"--zone={zone}", option);
    }

    public Task SwitchAsync(FirewallProfileDto profile, bool on) => FirewallActions.RunAsync("systemctl", on ? "enable" : "disable", "--now", "firewalld");
    public Task EnableRuleAsync(FirewallRuleDto rule, bool on) => throw new InvalidOperationException("firewalld kann Regeln nur löschen, nicht ausschalten.");
    public Task EditAsync(FirewallRuleDto old, FirewallRuleInput rule) => throw new InvalidOperationException("Lege bei firewalld eine neue Regel an und lösche die alte.");

    public async Task AddAsync(FirewallRuleInput rule, FirewallDto state)
    {
        foreach (var zone in rule.Scopes.Count > 0 ? rule.Scopes : state.Scopes ?? [])
            foreach (var option in AddOptions(rule)) await BothAsync(zone, option);
    }

    public Task DeleteAsync(FirewallRuleDto rule)
    {
        var parts = rule.Id.Split('|', 3);
        return BothAsync(parts[0], $"--remove-{(parts[1] == "rich" ? "rich-rule" : parts[1])}={parts[2]}");
    }

    public Task<Func<Task>> BackupAsync()
    {
        var on = Running();
        var zones = Directory.Exists("/etc/firewalld/zones") ? Directory.GetFiles("/etc/firewalld/zones", "*.xml").ToDictionary(f => f, File.ReadAllBytes) : [];
        return Task.FromResult<Func<Task>>(async () =>
        {
            if (Directory.Exists("/etc/firewalld/zones"))
                foreach (var file in Directory.GetFiles("/etc/firewalld/zones", "*.xml")) if (!zones.ContainsKey(file)) File.Delete(file);
            foreach (var (file, content) in zones) File.WriteAllBytes(file, content);
            if (!on) await FirewallActions.RunAsync("systemctl", "disable", "--now", "firewalld");
            else if (Running()) await FirewallActions.RunAsync(Command, "--reload");
            else await FirewallActions.RunAsync("systemctl", "enable", "--now", "firewalld");
        });
    }
}

/// <summary>Firewall des Macs. Sie prüft nur eingehende Verbindungen und unterscheidet nach Programmen, nicht nach Ports.</summary>
internal sealed class MacFirewall : IFirewall
{
    private const string Command = "/usr/libexec/ApplicationFirewall/socketfilterfw";
    public static bool Exists => File.Exists(Command);
    public string Kind => "mac";

    public FirewallDto Read()
    {
        static string Run(string option) => FirewallActions.RunAsync(Command, option).GetAwaiter().GetResult();
        return Parse(Run("--getglobalstate"), Run("--listapps"));
    }

    internal static FirewallDto Parse(string state, string apps)
    {
        var level = Regex.Match(state, @"State\s*=\s*(\d)") is { Success: true } m ? m.Groups[1].Value : state.Contains("enabled", StringComparison.OrdinalIgnoreCase) ? "1" : "0";
        var rules = Regex.Matches(apps, @"^\s*\d+\s*:\s*(/.+?)\s*\r?\n\s*\(\s*(Allow|Block)", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .Select(a => (Path: a.Groups[1].Value, Allow: a.Groups[2].Value.Equals("Allow", StringComparison.OrdinalIgnoreCase)))
            .Select(a => new FirewallRuleDto(a.Path, Path.GetFileNameWithoutExtension(a.Path), true, a.Allow, true, Program: a.Path, Locked: a.Path == Environment.ProcessPath)).ToList();
        return new FirewallDto("mac", [new FirewallProfileDto("all", level != "0", level == "2" ? "all" : "block", "allow", Active: true)], rules);
    }

    public Task SwitchAsync(FirewallProfileDto profile, bool on) => FirewallActions.RunAsync(Command, "--setglobalstate", on ? "on" : "off");
    public Task EnableRuleAsync(FirewallRuleDto rule, bool on) => throw new InvalidOperationException("Der Mac kann Regeln nur löschen, nicht ausschalten.");
    public Task EditAsync(FirewallRuleDto old, FirewallRuleInput rule) => AddAsync(rule with { Program = old.Program }, null!);
    public Task DeleteAsync(FirewallRuleDto rule) => FirewallActions.RunAsync(Command, "--remove", rule.Id);

    public async Task AddAsync(FirewallRuleInput rule, FirewallDto state)
    {
        if (rule.Program is not { } program) throw new ArgumentException("Bitte den ganzen Pfad des Programms angeben.");
        if (!File.Exists(program) && !Directory.Exists(program)) throw new ArgumentException("Dieses Programm gibt es auf dem Gerät nicht.");
        await FirewallActions.RunAsync(Command, "--add", program);
        await FirewallActions.RunAsync(Command, rule.Allow ? "--unblockapp" : "--blockapp", program);
    }

    /// <summary>Der Agent baut seine Verbindung selbst auf, die Firewall des Macs hält ihn nie auf. Zurückzunehmen ist nur ein halber Versuch.</summary>
    public Task<Func<Task>> BackupAsync() => Task.FromResult<Func<Task>>(() => Task.CompletedTask);
}
