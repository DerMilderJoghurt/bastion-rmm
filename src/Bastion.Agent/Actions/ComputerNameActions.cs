using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// „Computername ändern“ (ab Agent 0.83.0): der Name im Betriebssystem. Unter Windows gilt er nach dem nächsten Neustart, sonst sofort. Neu gestartet wird hier nie,
/// das ist ein eigener Auftrag.
/// </summary>
internal static class ComputerNameActions
{
    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        var name = args.GetValueOrDefault("name") ?? "";
        if (ComputerNames.Problem(name, OperatingSystem.IsWindows()) is { } problem) return new(false, problem);
        if (OperatingSystem.IsWindows()) return Windows(name, args.GetValueOrDefault("joinUser"), args.GetValueOrDefault("joinPassword"));
        if (Directory.Exists("/etc/pve")) return new(false, ComputerNames.Of(["pve-cluster"])[0].Text);
        return OperatingSystem.IsMacOS() ? await MacAsync(name) : await LinuxAsync(name);
    }

    // ---- Windows ----

    [SupportedOSPlatform("windows")]
    private static AgentActionResult Windows(string name, string? user, string? password)
    {
        // Der Server warnt nach dem letzten Inventar. Was es ganz verhindert, prüft der Agent noch einmal selbst.
        var found = LocalUserActions.IsDomainController() ? ["NTDS"] : ComputerNames.Blocking.Where(Active).ToList();
        if (ComputerNames.Of(found).FirstOrDefault(r => r.Blocks) is { } risk) return new(false, risk.Text);
        if (!InDomain()) return SetComputerNameEx(PhysicalDnsHostname, name) ? Changed(name) : new(false, Reason(Marshal.GetLastPInvokeError(), false));
        // Ohne Konto versucht es der Computer mit seinem eigenen. Das erlauben nur wenige Domänen.
        var own = !string.IsNullOrWhiteSpace(user);
        var code = NetRenameMachineInDomain(null, name, own ? user!.Trim() : null, own ? password ?? "" : null, AccountRename);
        return code == 0 ? Changed(name) : new(false, Reason(code, !own));
    }

    private static AgentActionResult Changed(string name) => new(true, $"Der Computer heißt nach dem nächsten Neustart „{name}“.");

    internal static string Reason(int code, bool alone) => code switch
    {
        5 when alone => "Die Domäne erlaubt dem Computer nicht, sich selbst umzubenennen. Bitte ein Domänenkonto angeben, das Computerkonten ändern darf.",
        5 => "Das angegebene Konto darf dieses Computerkonto in der Domäne nicht ändern.",
        86 or 1326 => "Benutzername oder Kennwort für die Domäne stimmt nicht.",
        52 or 2224 => "In der Domäne gibt es schon einen Computer mit diesem Namen.",
        1355 or 53 or 1722 or 1311 => "Das Gerät erreicht gerade keinen Domänencontroller.",
        1385 or 1331 or 1907 or 1909 => "Das angegebene Domänenkonto ist gesperrt, abgelaufen oder darf sich nicht anmelden.",
        _ => $"Windows hat den Namen nicht geändert: {new System.ComponentModel.Win32Exception(code).Message}",
    };

    [SupportedOSPlatform("windows")]
    private static bool Active(string service)
    {
        using var services = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null) return false;
        foreach (var name in service == "MSExchange" ? ["MSExchangeServiceHost", "MSExchangeIS"] : new[] { service })
        {
            using var key = services.OpenSubKey(name);
            if (key?.GetValue("Start") is int start && start != 4) return true;
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    private static bool InDomain()
    {
        if (NetGetJoinInformation(null, out var buffer, out var status) != 0) return false;
        NetApiBufferFree(buffer);
        return status == JoinedDomain;
    }

    private const int PhysicalDnsHostname = 5, JoinedDomain = 3, AccountRename = 2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetComputerNameExW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetComputerNameEx(int type, string name);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetRenameMachineInDomain(string? server, string name, string? account, string? password, int options);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);
    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    // ---- Linux ----

    private static async Task<AgentActionResult> LinuxAsync(string name)
    {
        const string Hosts = "/etc/hosts";
        var old = Environment.MachineName;
        var (code, output) = await UnixPackages.RunAsync("hostnamectl", ["set-hostname", name], TimeSpan.FromSeconds(30));
        if (code != 0) return new(false, $"hostnamectl hat den Namen nicht geändert: {output.Trim()}");
        var notes = "";
        try
        {
            // Debian trägt den eigenen Namen dort ein. Bliebe der alte stehen, dauert zum Beispiel jedes sudo ein paar Sekunden.
            if (File.Exists(Hosts) && await File.ReadAllTextAsync(Hosts) is var text && HostsFor(text, old, name) is { } fresh && fresh != text) await File.WriteAllTextAsync(Hosts, fresh);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notes = $" In {Hosts} steht noch der alte Name: {ex.Message}"; }
        // Auf gemieteten Servern setzt cloud-init den Namen beim Start zurück, solange es das nicht lassen soll.
        if (Directory.Exists("/etc/cloud") && !File.Exists("/etc/cloud/cloud-init.disabled"))
            try
            {
                const string Keep = "/etc/cloud/cloud.cfg.d/99-bastion-hostname.cfg";
                Directory.CreateDirectory("/etc/cloud/cloud.cfg.d");
                await File.WriteAllTextAsync(Keep, "# Bastion: Der Computername wurde von Hand geändert und bleibt so.\npreserve_hostname: true\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notes += " cloud-init kann den Namen beim nächsten Start zurücksetzen."; }
        return new(true, $"Der Computer heißt jetzt „{name}“.{notes}");
    }

    /// <summary>Ersetzt den alten Namen in den Zeilen für das Gerät selbst (127.x und ::1). Kurzname und voller Name bleiben getrennt.</summary>
    internal static string HostsFor(string text, string old, string name)
    {
        if (old.Length == 0) return text;
        var shortOld = old.Split('.')[0];
        return string.Join('\n', text.Split('\n').Select(line =>
        {
            var at = line.IndexOf('#');
            var (body, rest) = at < 0 ? (line, "") : (line[..at], line[at..]);
            if (!body.StartsWith("127.", StringComparison.Ordinal) && !body.StartsWith("::1", StringComparison.Ordinal)) return line;
            var from = 0;
            while (from < body.Length && !char.IsWhiteSpace(body[from])) from++;
            return body[..from] + System.Text.RegularExpressions.Regex.Replace(body[from..], @"\S+", m =>
                m.Value.Equals(shortOld, StringComparison.OrdinalIgnoreCase) ? name : m.Value.StartsWith(shortOld + ".", StringComparison.OrdinalIgnoreCase) ? name + m.Value[shortOld.Length..] : m.Value) + rest;
        }));
    }

    // ---- Mac ----

    private static async Task<AgentActionResult> MacAsync(string name)
    {
        // Name in den Systemeinstellungen, Name im lokalen Netz (….local) und Hostname im Terminal.
        foreach (var key in new[] { "ComputerName", "LocalHostName", "HostName" })
        {
            var (code, output) = await UnixPackages.RunAsync("/usr/sbin/scutil", ["--set", key, name], TimeSpan.FromSeconds(30));
            if (code != 0) return new(false, $"macOS hat den Namen nicht geändert ({key}): {output.Trim()}");
        }
        return new(true, $"Der Computer heißt jetzt „{name}“.");
    }
}
