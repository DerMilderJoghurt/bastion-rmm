using System.Text;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Ein NAS, das Bastion in der Demo per SSH liest (ab 0.83.0). Es antwortet wie ein echtes, ausgewertet wird es mit demselben Code.</summary>
internal static class DemoSsh
{
    public const string HostKey = "ssh-ed25519 SHA256:DemoDemoDemoDemoDemoDemoDemoDemoDemoDemoDem";
    private const string Software = "SSH-2.0-OpenSSH_9.9", Password = "beispiel-ssh";
    private const long Tb = 1_000_000_000_000 / 1024;
    private static readonly string Script = new UnixSystem().Steps[0].Text;

    public static DeviceSecrets Secrets => new(SshPassword: Password);

    /// <summary>Anmelden mit jedem anderen Kennwort lehnt es ab, damit sich auch der Verbindungstest ausprobieren lässt.</summary>
    public static SshAnswer Answer(SshOrder order, string? output) => output is null
        ? new(SshStates.Unreachable, "Das Gerät ist über SSH nicht erreichbar.", null, null, null, [])
        : order.Access.HostKey is { } known && known != HostKey ? new(SshStates.HostKey, "Das Gerät zeigt einen anderen SSH-Schlüssel als bisher. Bastion hat sich nicht angemeldet.", order.Host, HostKey, Software, [])
        : order.Access.Password != Password && order.Access.PrivateKey is null ? new(SshStates.Login, "Benutzer oder Kennwort stimmt nicht.", order.Host, HostKey, Software, [])
        : new(SshStates.Ok, "", order.Host, HostKey, Software, [.. order.Steps.Select(s => s.Text == "uname -a" ? new("Linux demo 6.6.0 #1 SMP x86_64 GNU/Linux\n", 0) : s.Text == Script ? new SshStepResult(output, 0) : new("", 127))]);

    public static SshReading Read(string output, DateTimeOffset now) => new UnixSystem().Read([new(output, 0)], now)!;

    /// <summary>Ausgabe des Skripts aus <see cref="UnixSystem"/>.</summary>
    public static string Nas(string name, string model, string mac, long uptime, (string Name, long Speed, ulong In, ulong Out)[] ports, DateTimeOffset now)
    {
        var busy = 14 + now.Minute % 7;
        var text = new StringBuilder();
        void Section(string key, string content) => text.Append("\n@@").Append(key).Append('\n').Append(content).Append('\n');
        Section("kernel", "Linux 6.6.0 x86_64");
        Section("host", name);
        Section("os", "NAME=\"Beispiel NAS OS\"\nPRETTY_NAME=\"Beispiel NAS OS 7.2.1\"\nVERSION_ID=\"7.2.1\"");
        Section("df", $"Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/md0 8191352 2867000 5324352 35% /\n/dev/mapper/vol1 {16 * Tb} {11 * Tb} {5 * Tb} 69% /volume1");
        Section("stat1", "cpu 1000 0 500 10000 0 0 0 0 0 0");
        Section("stat2", $"cpu {1000 + busy} 0 500 {10100 - busy} 0 0 0 0 0 0");
        Section("uptime", $"{uptime}.00 0.00");
        Section("mem", "MemTotal: 8142000 kB\nMemFree: 512000 kB\nMemAvailable: 5210000 kB");
        Section("md", "md1 : active raid5 sda3[0] sdb3[1] sdc3[2] sdd3[3]\n      17567400960 blocks level 5, 64k chunk, algorithm 2 [4/4] [UUUU]\nmd0 : active raid1 sda1[0] sdb1[1]\n      8191352 blocks [2/2] [UU]");
        Section("vendor", "Beispiel");
        Section("product", model.Replace("Beispiel ", "", StringComparison.Ordinal));
        Section("serial", "BSP-NAS-2041");
        Section("temp", (41 + now.Hour % 5) * 1000 + "\n38000");
        Section("fan", "fan1|1180|0|0|\nfan2|1210|0|0|");
        Section("net", "lo||772|0x9|unknown|1|00:00:00:00:00:00|||90000|90000|0|0|0|0|\n" + string.Join('\n', ports.Select(p => $"{p.Name}||1|0x1003|up|1|{mac.ToLowerInvariant()}|{p.Speed / 1_000_000}|full|{p.In}|{p.Out}|0|0|0|0|")));
        Section("end", "");
        return text.ToString();
    }
}
