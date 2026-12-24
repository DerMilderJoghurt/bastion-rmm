using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

[SupportedOSPlatform("windows")]
internal static class WindowsSystem
{
    private static List<T> Query<T>(string scope, string wql, Func<ManagementBaseObject, T?> map) where T : class
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(30) });
            using var results = searcher.Get();
            var list = new List<T>();
            foreach (var o in results) using (o) if (map(o) is { } row) list.Add(row);
            return list;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException) { return []; }
    }

    private const string Cim = @"\\.\root\CIMV2";
    private static string? Text(ManagementBaseObject o, string name) => o.Text(name)?.Trim() is { Length: > 0 } s ? s : null;
    private static long Number(ManagementBaseObject o, string name) => long.TryParse(o.Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    private static int? Value(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name) as int?;
    }

    // ---- Sicherheit ----
    private static (DateTime At, SystemFactDto? Fact) _activation;

    public static List<SystemFactDto> Security()
    {
        var list = new List<SystemFactDto>();
        var secure = Value(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        var uefi = Value(@"SYSTEM\CurrentControlSet\Control", "PEFirmwareType") is { } type ? type == 2 : secure is not null;
        list.Add(new("Startart", uefi ? "UEFI" : "BIOS"));
        list.Add(secure == 1 ? new("Secure Boot", "An", "ok") : uefi ? new("Secure Boot", "Aus", "warn") : new("Secure Boot", "Nicht möglich ohne UEFI"));
        var tpm = Query(@"\\.\root\CIMV2\Security\MicrosoftTpm", "SELECT * FROM Win32_Tpm", o => new Tuple<bool, string?>(Text(o, "IsEnabled_InitialValue") == "True" && Text(o, "IsActivated_InitialValue") == "True", Text(o, "SpecVersion")?.Split(',')[0].Trim())).FirstOrDefault();
        list.Add(tpm is null ? new("TPM", "Nicht vorhanden oder im BIOS aus", "warn") : new("TPM", $"{(tpm.Item1 ? "Aktiv" : "Vorhanden, aber nicht aktiv")}{(tpm.Item2 is { } v ? $", Version {v}" : "")}", tpm.Item1 ? "ok" : "warn"));
        if (Activation() is { } activation) list.Add(activation);
        // Bit 2 = Speicherintegrität, 1 = Credential Guard.
        if (Query(@"\\.\root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard", o => o["SecurityServicesRunning"] as uint[]).FirstOrDefault() is { } running)
        {
            list.Add(running.Contains(2u) ? new("Speicherintegrität", "An", "ok") : new("Speicherintegrität", "Aus"));
            list.Add(running.Contains(1u) ? new("Credential Guard", "An", "ok") : new("Credential Guard", "Aus"));
        }
        list.Add((Value(@"SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL") ?? 0) > 0 ? new("Schutz der Anmeldedaten (LSA)", "An", "ok") : new("Schutz der Anmeldedaten (LSA)", "Aus oder Vorgabe"));
        list.Add(Value(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA") == 0 ? new("Benutzerkontensteuerung (UAC)", "Aus", "bad") : new("Benutzerkontensteuerung (UAC)", "An", "ok"));
        var rdp = Value(@"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") == 0;
        var nla = Value(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp", "UserAuthentication") != 0;
        list.Add(!rdp ? new("Remotedesktop (RDP)", "Aus", "ok") : nla ? new("Remotedesktop (RDP)", "An, mit Anmeldung auf Netzwerkebene") : new("Remotedesktop (RDP)", "An, ohne Anmeldung auf Netzwerkebene", "warn"));
        var smb1 = Value(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") is { } start && start != 4 && Value(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1") != 0;
        list.Add(smb1 ? new("SMB 1", "An", "bad") : new("SMB 1", "Aus", "ok"));
        using (var logon = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon"))
            if (logon?.Text("AutoAdminLogon") == "1") list.Add(new("Automatische Anmeldung", "An", "warn"));
        return list;
    }

    /// <summary>Die Abfrage weckt den Lizenzdienst und dauert, deshalb höchstens zweimal am Tag.</summary>
    private static SystemFactDto? Activation()
    {
        if (DateTime.UtcNow - _activation.At < TimeSpan.FromHours(12)) return _activation.Fact;
        var status = Query(Cim, "SELECT LicenseStatus, GracePeriodRemaining, Description FROM SoftwareLicensingProduct WHERE ApplicationID = '55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL",
            o => new Tuple<long, long, string?>(Number(o, "LicenseStatus"), Number(o, "GracePeriodRemaining"), Text(o, "Description"))).MaxBy(p => p.Item1 == 1);
        SystemFactDto? fact = status is null ? null : new("Windows-Aktivierung", status.Item1 switch
        {
            1 => "Aktiviert" + (status.Item2 > 0 ? $", noch {status.Item2 / 1440} Tage gültig" : ""), 2 or 3 or 6 => $"Übergangszeit, noch {status.Item2 / 1440} Tage", 5 => "Benachrichtigung, nicht aktiviert", _ => "Nicht aktiviert",
        } + Channel(status.Item3), status.Item1 == 1 ? "ok" : "warn");
        _activation = (DateTime.UtcNow, fact);
        return fact;
    }

    internal static string Channel(string? description)
        => description is null ? "" : description.Contains("VOLUME_KMS", StringComparison.Ordinal) ? " (KMS)" : description.Contains("VOLUME_MAK", StringComparison.Ordinal) ? " (MAK)" : description.Contains("OEM", StringComparison.Ordinal) ? " (OEM)" : description.Contains("RETAIL", StringComparison.Ordinal) ? " (Retail)" : "";

    // ---- Netzwerk ----
    public static List<RouteDto> Routes()
        => Query(@"\\.\root\StandardCimv2", "SELECT DestinationPrefix, NextHop, InterfaceAlias, RouteMetric FROM MSFT_NetRoute WHERE Store = 1",
            o => Text(o, "DestinationPrefix") is not { } target || !IsUseful(target) ? null : new RouteDto(target, Text(o, "NextHop") is { } hop && hop is not ("0.0.0.0" or "::") ? hop : null, Text(o, "InterfaceAlias"), (int)Number(o, "RouteMetric")));

    /// <summary>Einträge für eigene Adressen, Broadcast und Multicast legt Windows für jeden Adapter an.</summary>
    internal static bool IsUseful(string target)
        => !target.StartsWith("127.", StringComparison.Ordinal) && !target.StartsWith("224.", StringComparison.Ordinal) && !target.EndsWith(".255/32", StringComparison.Ordinal) && !target.StartsWith("255.", StringComparison.Ordinal)
           && !target.EndsWith("/128", StringComparison.Ordinal) && !target.StartsWith("ff00", StringComparison.OrdinalIgnoreCase) && !target.StartsWith("fe80", StringComparison.OrdinalIgnoreCase);

    /// <summary>Proxy des Systems. Anmeldedaten stehen dort nicht.</summary>
    public static string? Proxy()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections");
        // Aufbau: Version, Zähler, Art (3 = Proxy), Länge, Text.
        return key?.GetValue("WinHttpSettings") is byte[] { Length: > 16 } raw && (raw[8] & 2) != 0 && BitConverter.ToInt32(raw, 12) is > 0 and < 1000 and var n && raw.Length >= 16 + n
            ? CleanText.Of(System.Text.Encoding.ASCII.GetString(raw, 16, n)) : null;
    }

    // ---- Freigaben, Drucker, Treiber ----
    public static List<ShareDto> Shares()
        => Query(Cim, "SELECT Name, Path, Description, Type FROM Win32_Share", o => Text(o, "Name") is not { } name || (Number(o, "Type") & 3) == 1 ? null
            : new ShareDto(name, Text(o, "Path"), "SMB", Text(o, "Description"), name.EndsWith('$')));

    public static List<PrinterDto> Printers()
        => Query(Cim, "SELECT Name, DriverName, PortName, Default, Shared, WorkOffline, PrinterStatus, DetectedErrorState FROM Win32_Printer", o => Text(o, "Name") is not { } name ? null
            : new PrinterDto(name, Text(o, "DriverName"), Text(o, "PortName"), Text(o, "Default") == "True", Text(o, "Shared") == "True",
                Text(o, "WorkOffline") == "True" ? "Offline" : Number(o, "DetectedErrorState") switch { 4 => "Kein Papier", 5 => "Wenig Toner", 6 => "Kein Toner", 7 => "Klappe offen", 8 => "Papierstau", 9 => "Offline", 10 => "Wartung nötig", 11 => "Ausgabefach voll", _ => Number(o, "PrinterStatus") switch { 4 => "Druckt", 7 => "Offline", 6 => "Angehalten", _ => "Bereit" } }));

    /// <summary>Treiber anderer Hersteller. Die von Windows selbst kommen und gehen mit dem System.</summary>
    public static List<DriverDto> Drivers()
    {
        var list = new HashSet<DriverDto>();
        using var classes = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class");
        foreach (var id in classes?.GetSubKeyNames() ?? [])
            try
            {
                using var group = classes!.OpenSubKey(id);
                var kind = group?.Text("Class");
                foreach (var number in (group?.GetSubKeyNames() ?? []).Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)))
                {
                    using var key = group!.OpenSubKey(number);
                    if (key?.Text("DriverDesc") is not { Length: > 0 } name || key.Text("ProviderName") is not { Length: > 0 } provider || provider.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                    var date = DateTime.TryParseExact(key.Text("DriverDate"), ["M-d-yyyy", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
                    list.Add(new(name, provider, key.Text("DriverVersion"), date, kind));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return [.. list];
    }

    // ---- Zertifikate ----
    private static readonly (string Name, string Label)[] Stores = [("My", "Eigene Zertifikate"), ("WebHosting", "Webhosting"), ("Remote Desktop", "Remotedesktop")];

    public static List<CertificateDto> Certificates()
    {
        var list = new List<CertificateDto>();
        foreach (var (name, label) in Stores)
            try
            {
                using var store = new X509Store(name, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                foreach (var cert in store.Certificates) using (cert) list.Add(SystemInventory.Certificate(cert, label, cert.HasPrivateKey));
            }
            catch (CryptographicException) { }
        return list;
    }

    // ---- Ereignisse ----
    public static List<SystemEventDto> Events()
    {
        var list = new List<SystemEventDto>();
        foreach (var log in new[] { "System", "Application" })
            try
            {
                var query = new EventLogQuery(log, PathType.LogName, $"*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= {(long)TimeSpan.FromDays(SystemInventory.EventDays).TotalMilliseconds}]]]") { ReverseDirection = true };
                using var reader = new EventLogReader(query);
                // Den Text sucht Windows in der Datei des Anbieters, das dauert. Einmal je Art reicht.
                var texts = new Dictionary<(string?, int), string>();
                for (var n = 0; n < SystemInventory.EventLimit && reader.ReadEvent(TimeSpan.FromSeconds(5)) is { } record; n++)
                    using (record)
                    {
                        if (record.TimeCreated is not { } at) continue;
                        if (!texts.TryGetValue((record.ProviderName, record.Id), out var message))
                        {
                            try { message = CleanText.Of(record.FormatDescription()) ?? ""; } catch (EventLogException) { message = ""; }
                            if (message.Length == 0) message = string.Join(" ", record.Properties.Select(p => p.Value?.ToString()).Where(v => v is { Length: > 0 and < 200 })) is { Length: > 0 } values ? CleanText.Of(values)! : "Ohne Beschreibung";
                            texts[(record.ProviderName, record.Id)] = message;
                        }
                        list.Add(new(new DateTimeOffset(at).ToUniversalTime(), record.Level switch { 1 => "critical", 2 => "error", _ => "warning" }, log == "System" ? "System" : "Anwendung", record.ProviderName ?? "Unbekannt", record.Id.ToString(CultureInfo.InvariantCulture), message, 1));
                    }
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { }
        return list;
    }
}

/// <summary>Offene Ports mit dem Programm, das sie geöffnet hat.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsPorts
{
    private const int V4 = 2, V6 = 23, TcpListener = 3, UdpOwner = 1;

    public static List<OpenPortDto> List()
    {
        var names = new Dictionary<int, string?>();
        string? Name(int pid)
        {
            if (names.TryGetValue(pid, out var name)) return name;
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); name = pid == 4 ? "System" : p.ProcessName; } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { name = null; }
            return names[pid] = name;
        }
        return [.. Read(V4, true), .. Read(V6, true), .. Read(V4, false), .. Read(V6, false)];

        // Zeilen: TCP v4 = Status, Adresse, Port, Gegenstelle, Port, PID; TCP v6 = Adresse 16, Zone, Port, Gegenstelle 16, Zone, Port, Status, PID; UDP ohne Gegenstelle.
        IEnumerable<OpenPortDto> Read(int family, bool tcp)
        {
            var size = 0;
            _ = tcp ? GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpListener, 0) : GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, UdpOwner, 0);
            if (size == 0) return [];
            var buffer = Marshal.AllocHGlobal(size += 4096);
            try
            {
                if ((tcp ? GetExtendedTcpTable(buffer, ref size, false, family, TcpListener, 0) : GetExtendedUdpTable(buffer, ref size, false, family, UdpOwner, 0)) != 0) return [];
                var (row, address, port, pid) = (tcp, family) switch { (true, V4) => (24, 4, 8, 20), (true, _) => (56, 0, 20, 52), (false, V4) => (12, 0, 4, 8), _ => (28, 0, 20, 24) };
                var list = new List<OpenPortDto>();
                for (int i = 0, n = Marshal.ReadInt32(buffer); i < n; i++)
                {
                    var at = buffer + 4 + i * row;
                    var bytes = new byte[family == V4 ? 4 : 16];
                    Marshal.Copy(at + address, bytes, 0, bytes.Length);
                    list.Add(SystemInventory.Port(tcp ? "TCP" : "UDP", new IPAddress(bytes), Marshal.ReadByte(at + port) << 8 | Marshal.ReadByte(at + port + 1), Name(Marshal.ReadInt32(at + pid))));
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, uint reserved);
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int kind, uint reserved);
}
