using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Windows Defender Firewall. Liest aus der Registrierung, weil PowerShell für alle Regeln oft eine halbe Minute braucht,
/// und ändert über die Befehle von Windows.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsFirewall : IFirewall
{
    private const string Local = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
    private const string Gpo = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";
    private const string Mdm = Local + @"\Mdm";
    private const int MaxRules = 5000;

    public string Kind => "windows";

    /// <summary>Ob sie im Netz, in dem das Gerät gerade hängt, an ist (ab 0.106.0).</summary>
    public static bool On()
    {
        var active = ActiveProfiles();
        var profiles = new[] { Profile("domain", "DomainProfile", ["DomainProfile"], (active & 1) != 0), Profile("private", "StandardProfile", ["PrivateProfile", "StandardProfile"], (active & 2) != 0), Profile("public", "PublicProfile", ["PublicProfile", "StandardProfile"], (active & 4) != 0) };
        return !ServiceDisabled() && (profiles.Any(p => p.Active) ? profiles.Where(p => p.Active) : profiles).All(p => p.Enabled);
    }

    // ---- Lesen ----
    public FirewallDto Read()
    {
        var active = ActiveProfiles();
        var profiles = new List<FirewallProfileDto>
        {
            Profile("domain", "DomainProfile", ["DomainProfile"], (active & 1) != 0),
            Profile("private", "StandardProfile", ["PrivateProfile", "StandardProfile"], (active & 2) != 0),
            Profile("public", "PublicProfile", ["PublicProfile", "StandardProfile"], (active & 4) != 0),
        };
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Resolve(string text) => names.TryGetValue(text, out var known) ? known : names[text] = LoadIndirect(text);
        var rules = Rules(Gpo, "gpo", Resolve).Concat(Rules(Mdm, "mdm", Resolve)).Concat(Rules(Local, null, Resolve))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new FirewallDto(Kind, profiles, rules.Take(MaxRules).ToList(), ["domain", "private", "public"], Math.Max(0, rules.Count - MaxRules),
            ServiceDisabled() ? "Der Firewalldienst von Windows ist deaktiviert. Die Profile und Regeln wirken deshalb nicht." : null);
    }

    private static FirewallProfileDto Profile(string key, string local, string[] policy, bool active)
    {
        // Eine Richtlinie zählt je Einstellung: Sie kann nur den Schalter vorgeben und alles andere offen lassen.
        (int Value, string? From)? Setting(string name)
        {
            foreach (var (root, from) in new[] { (Gpo, "gpo"), (Mdm, "mdm") })
                foreach (var profile in policy)
                    if (Number($@"{root}\{profile}", name) is { } value) return (value, from);
            return Number($@"{Local}\{local}", name) is { } own ? (own, null) : null;
        }
        var enabled = Setting("EnableFirewall");
        var inbound = Setting("DoNotAllowExceptions")?.Value == 1 ? "all" : Setting("DefaultInboundAction")?.Value == 0 ? "allow" : "block";
        return new FirewallProfileDto(key, (enabled?.Value ?? 1) == 1, inbound, Setting("DefaultOutboundAction")?.Value == 1 ? "block" : "allow", active,
            enabled?.From, Setting("AllowLocalPolicyMerge") is { Value: 0, From: not null });
    }

    private static int? Number(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name) as int?;
    }

    private static IEnumerable<FirewallRuleDto> Rules(string root, string? policy, Func<string, string?> resolve)
    {
        using var key = Registry.LocalMachine.OpenSubKey(root + @"\FirewallRules");
        if (key is null) yield break;
        var own = Environment.ProcessPath;
        foreach (var id in key.GetValueNames())
            if (key.Text(id) is string text && WindowsFirewallRule.Parse(id, text, policy, resolve, own) is { } rule) yield return rule;
    }

    private static bool ServiceDisabled() => Number(@"SYSTEM\CurrentControlSet\Services\MpsSvc", "Start") == 4;

    /// <summary>Welche Profile gerade gelten: 1 Domäne, 2 privat, 4 öffentlich.</summary>
    private static int ActiveProfiles()
    {
        try
        {
            if (Type.GetTypeFromProgID("HNetCfg.FwPolicy2") is not { } type || Activator.CreateInstance(type) is not { } policy) return 0;
            try { return Convert.ToInt32(type.InvokeMember("CurrentProfileTypes", BindingFlags.GetProperty, null, policy, null), System.Globalization.CultureInfo.InvariantCulture); }
            finally { Marshal.FinalReleaseComObject(policy); }
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or InvalidCastException or MissingMemberException) { return 0; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, [Out] char[] buffer, int size, IntPtr reserved);

    private static string? LoadIndirect(string text)
    {
        var buffer = new char[1024];
        return SHLoadIndirectString(text, buffer, buffer.Length, IntPtr.Zero) == 0 ? new string(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0'))) : null;
    }

    // ---- Ändern ----
    private static async Task RunAsync(string script, Dictionary<string, string> args)
    {
        var result = await PowerShellRunner.RunAsync(script, args, TimeSpan.FromSeconds(20));
        if (result.ExitCode != 0 || result.Error.Length > 0) throw new InvalidOperationException(result.Error.Length > 0 ? result.Error : $"Windows meldet Fehler {result.ExitCode}.");
    }

    public async Task SwitchAsync(FirewallProfileDto profile, bool on)
    {
        await RunAsync("Set-NetFirewallProfile -Name $env:BASTION_ARG_PROFILE -Enabled $env:BASTION_ARG_ON", new() { ["profile"] = profile.Key, ["on"] = on ? "True" : "False" });
        if (Read().Profiles.First(p => p.Key == profile.Key).Enabled != on) throw new InvalidOperationException("Windows hat die Änderung angenommen, der Zustand ist aber gleich geblieben.");
    }

    // -Name nimmt Platzhalter an, eckige Klammern im Namen träfen sonst andere Regeln.
    private const string Id = "[WildcardPattern]::Escape($env:BASTION_ARG_ID)";

    public Task EnableRuleAsync(FirewallRuleDto rule, bool on)
        => RunAsync($"Set-NetFirewallRule -Name ({Id}) -Enabled $env:BASTION_ARG_ON", new() { ["id"] = rule.Id, ["on"] = on ? "True" : "False" });

    public Task DeleteAsync(FirewallRuleDto rule) => RunAsync($"Remove-NetFirewallRule -Name ({Id})", new() { ["id"] = rule.Id });

    /// <summary>Jeder Parameter der Befehle kommt als Umgebungsvariable, Listen durch Komma getrennt.</summary>
    private const string Collect = """
        $p = @{}
        foreach ($n in 'DisplayName','NewDisplayName','Direction','Action','Protocol','Program','Description') {
            $v = [Environment]::GetEnvironmentVariable("BASTION_ARG_$n"); if ($v) { $p[$n] = $v }
        }
        foreach ($n in 'Profile','LocalPort','RemotePort','RemoteAddress') {
            $v = [Environment]::GetEnvironmentVariable("BASTION_ARG_$n"); if ($v) { $p[$n] = $v.Split(',') }
        }
        """;

    public Task AddAsync(FirewallRuleInput rule, FirewallDto state)
        => RunAsync(Collect + "\nNew-NetFirewallRule @p -Enabled True | Out-Null", WindowsFirewallRule.Parameters(rule, null));

    public Task EditAsync(FirewallRuleDto old, FirewallRuleInput rule)
    {
        var changes = WindowsFirewallRule.Parameters(rule, old);
        if (changes.Count == 0) return Task.CompletedTask;
        changes["id"] = old.Id;
        return RunAsync(Collect + $"\nSet-NetFirewallRule -Name ({Id}) @p", changes);
    }

    public async Task<Func<Task>> BackupAsync()
    {
        var file = Path.Combine(AgentPaths.DefaultDataDirectory(), $"firewall-{Guid.NewGuid():N}.wfw");
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        await FirewallActions.RunAsync(netsh, "advfirewall", "export", file);
        var done = false;
        // Nach dem Prüfen wird die Datei nicht mehr gebraucht, egal wie es ausging.
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => { if (!done) File.Delete(file); }, TaskScheduler.Default);
        return async () =>
        {
            await FirewallActions.RunAsync(netsh, "advfirewall", "import", file);
            done = true;
            File.Delete(file);
        };
    }
}

/// <summary>Eine Regel, wie Windows sie in der Registrierung ablegt: „v2.31|Action=Allow|Active=TRUE|Dir=In|Protocol=6|LPort=3389|…“.</summary>
internal static class WindowsFirewallRule
{
    /// <param name="resolve">Löst Verweise wie „@FirewallAPI.dll,-28775“ in der Sprache des Geräts auf.</param>
    /// <param name="own">Programm des Agents; Regeln dafür sind gesperrt.</param>
    public static FirewallRuleDto? Parse(string id, string text, string? policy, Func<string, string?> resolve, string? own)
    {
        var parts = text.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || !parts[0].StartsWith('v')) return null;
        var fields = parts.Skip(1).Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1], StringComparer.OrdinalIgnoreCase);
        string? One(string key) => fields[key].FirstOrDefault();
        string? Many(params string[] keys) => keys.SelectMany(k => fields[k]).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } all ? string.Join(", ", all) : null;
        string? Text(string? value) => value is null || value[0] != '@' ? value : resolve(value) ?? Package(value);

        var name = Text(One("Name") is { Length: > 0 } n ? n : null) ?? id;
        var program = One("App");
        var group = One("EmbedCtxt");
        var service = One("Svc");
        var app = One("AppPkgId") is not null || One("PFN") is not null;
        var remote = string.Join(", ", fields["RA4"].Concat(fields["RA6"]).Select(Address).Distinct(StringComparer.OrdinalIgnoreCase));
        var localAddress = string.Join(", ", fields["LA4"].Concat(fields["LA6"]).Select(Address).Distinct(StringComparer.OrdinalIgnoreCase));
        var scopes = fields["Profile"].Select(p => p.ToLowerInvariant()).Where(p => p is "domain" or "private" or "public").Distinct().ToList();
        string?[] extra =
        [
            service is { Length: > 0 } and not "*" ? $"Dienst {service}" : null,
            app ? "App aus dem Microsoft Store" : null,
            localAddress.Length > 0 ? $"Adresse am Gerät {localAddress}" : null,
            Many("ICMP4", "ICMP6") is { } icmp ? $"ICMP {icmp}" : null,
            One("Security") is not null || One("Auth") is not null ? "nur gesicherte Verbindungen" : null,
            One("LUAuth") is not null || One("LUOwn") is not null ? "nur für einen Benutzer" : null,
            Many("IF") is not null || Many("IFType") is not null ? "nur für bestimmte Netzwerkkarten" : null,
        ];
        var isOwn = own is not null && program is not null && string.Equals(Environment.ExpandEnvironmentVariables(program), own, StringComparison.OrdinalIgnoreCase);
        return new FirewallRuleDto(id, name, In: !"Out".Equals(One("Dir"), StringComparison.OrdinalIgnoreCase), Allow: !"Block".Equals(One("Action"), StringComparison.OrdinalIgnoreCase),
            Enabled: "TRUE".Equals(One("Active"), StringComparison.OrdinalIgnoreCase), scopes.Count is 0 or 3 ? null : scopes, Protocol(One("Protocol")),
            Many("LPort", "LPort2_10", "LPort2_20", "LPort2_24", "LPort2_29"), Many("RPort", "RPort2_10"), remote.Length > 0 ? remote : null, program, policy,
            Builtin: group is { Length: > 0 } || app, Locked: isOwn, string.Join(", ", extra.OfType<string>()) is { Length: > 0 } more ? more : null,
            Text(One("Desc") is { Length: > 0 } d ? d : null) is { } description ? description.Length > 300 ? description[..300] + " …" : description : null);
    }

    /// <summary>„@{Hersteller.App_1.0_x64__kennung?ms-resource://…}“ von Apps, die für den Dienst nicht lesbar sind.</summary>
    private static string? Package(string text)
        => text.StartsWith("@{", StringComparison.Ordinal) && text.IndexOfAny(['_', '?', '}']) is > 2 and var end ? text[2..end] : null;

    internal static string? Protocol(string? number) => number switch
    {
        null or "" or "256" => null,
        "1" => "ICMPv4", "2" => "IGMP", "6" => "TCP", "17" => "UDP", "41" => "IPv6", "47" => "GRE", "50" => "ESP", "51" => "AH", "58" => "ICMPv6",
        _ => $"Nr. {number}",
    };

    /// <summary>„192.0.2.0/255.255.255.0“ wird zu „192.0.2.0/24“.</summary>
    internal static string Address(string text)
    {
        if (text.Split('/') is not [var address, var mask] || !mask.Contains('.') || !IPAddress.TryParse(mask, out var ip)) return text;
        var bits = ip.GetAddressBytes().Sum(b => int.PopCount(b));
        return bits == 32 ? address : $"{address}/{bits}";
    }

    /// <summary>Parameter für New-NetFirewallRule bzw. bei <paramref name="old"/> für Set-NetFirewallRule, dort nur das Geänderte.</summary>
    internal static Dictionary<string, string> Parameters(FirewallRuleInput rule, FirewallRuleDto? old)
    {
        static string List(IEnumerable<string> items) => string.Join(',', items) is { Length: > 0 } text ? text : "Any";
        static string Same(string? text) => (text ?? "").Replace(" ", "");
        var p = new Dictionary<string, string>();
        var ports = string.Join(',', rule.Port);
        if (old is null)
        {
            p["DisplayName"] = rule.Name;
            p["Direction"] = rule.In ? "Inbound" : "Outbound";
            p["Description"] = "Angelegt mit Bastion RMM.";
        }
        else
        {
            if (old.In != rule.In) throw new ArgumentException("Die Richtung einer Regel lässt sich nicht ändern. Lege dafür eine neue Regel an.");
            var fixedChanged = rule.Name != old.Name || rule.Protocol != old.Protocol || ports != Same(rule.In ? old.LocalPort : old.RemotePort) || rule.Program != old.Program;
            if (old.Builtin && fixedChanged) throw new ArgumentException("Bei mitgelieferten Regeln lassen sich nur Aktion, Profile und Gegenstelle ändern.");
            if (rule.Name != old.Name) p["NewDisplayName"] = rule.Name;
        }
        if (old is null || old.Allow != rule.Allow) p["Action"] = rule.Allow ? "Allow" : "Block";
        if (old is null || !rule.Scopes.Order().SequenceEqual((old.Scopes ?? []).Order())) p["Profile"] = List(rule.Scopes);
        if (old is null || rule.Protocol != old.Protocol || ports != Same(rule.In ? old.LocalPort : old.RemotePort))
        {
            p["Protocol"] = rule.Protocol ?? "Any";
            // Nur TCP und UDP haben Ports, andere Protokolle lehnen selbst „Any“ nicht ab.
            p[rule.In ? "LocalPort" : "RemotePort"] = List(rule.Port);
        }
        if (old is null ? rule.Program is not null : rule.Program != old.Program) p["Program"] = rule.Program ?? "Any";
        if (old is null || string.Join(',', rule.Remote) != Same(old.Remote)) p["RemoteAddress"] = List(rule.Remote);
        return p;
    }
}
