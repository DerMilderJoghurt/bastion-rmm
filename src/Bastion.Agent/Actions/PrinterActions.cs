using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Drucker ändern und löschen (ab 0.79.0). Windows über die Druckverwaltung von PowerShell, Linux und Mac über CUPS. Eine neue IP-Adresse
/// bekommt einen eigenen Anschluss, der alte verschwindet nur, wenn ihn kein anderer Drucker mehr braucht.
/// </summary>
public static class PrinterActions
{
    internal sealed record Ask(string Name, string? Port = null);

    public static async Task<AgentActionResult> RunAsync(string op, string data)
    {
        if (op == "save")
        {
            if (JsonSerializer.Deserialize<PrinterOrder>(data, JsonSerializerOptions.Web) is not { } order) return new(false, "Unvollständiger Auftrag.");
            if (PrinterRules.Error(order) is { } wrong) return new(false, wrong);
            var now = Find(order.Old);
            if (now is null) return new(false, $"Den Drucker „{order.Old}“ gibt es auf dem Gerät nicht mehr.");
            if (now.Locked is { } no) return new(false, no);
            if (order.Port is { Length: > 0 } port && now.Port != port) return new(false, $"Der Drucker hängt inzwischen am Anschluss „{now.Port}“. Bitte neu ansehen.");
            if (order.Name != order.Old && Find(order.Name) is not null && !order.Name.Equals(order.Old, StringComparison.OrdinalIgnoreCase)) return new(false, $"Einen Drucker mit dem Namen „{order.Name}“ gibt es schon.");
            return OperatingSystem.IsWindows() ? await SaveWindowsAsync(order, now) : SaveCups(order, now);
        }
        if (JsonSerializer.Deserialize<Ask>(data, JsonSerializerOptions.Web) is not { Name.Length: > 0 } ask) return new(false, "Der Drucker fehlt.");
        var all = All();
        var printer = Find(ask.Name, all);
        if (op == "delete" && printer is null) return new(true, $"Der Drucker „{ask.Name}“ war schon gelöscht.");
        if (printer is null) return new(false, $"Den Drucker „{ask.Name}“ gibt es auf dem Gerät nicht mehr.");
        if (op != "inspect" && printer.Locked is { } locked) return new(false, locked);
        return op switch
        {
            "inspect" => new(true, "", JsonSerializer.Serialize(OperatingSystem.IsWindows() ? await InspectWindowsAsync(printer, all) : InspectCups(printer), CleanTextConverter.Web)),
            "delete" or "test" or "purge" or "pause" or "resume" => OperatingSystem.IsWindows() ? await SimpleWindowsAsync(op, printer) : SimpleCups(op, printer),
            "default" => OperatingSystem.IsWindows() ? DefaultWindows(printer) : SimpleCups(op, printer),
            _ => new(false, "Unbekannte Aktion."),
        };
    }

    private static List<PrinterDto> All() => OperatingSystem.IsWindows() ? WindowsSystem.Printers() : [.. Cups.Printers() ?? []];
    private static PrinterDto? Find(string name, List<PrinterDto>? all = null) => (all ?? All()).FirstOrDefault(p => p.Name.Equals(name, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    private static string Done(string op, string name) => op switch
    {
        "delete" => $"Drucker „{name}“ gelöscht.", "test" => $"Testseite an „{name}“ geschickt.", "purge" => $"Warteschlange von „{name}“ geleert.",
        "pause" => $"„{name}“ ist angehalten. Neue Aufträge warten, bis du ihn fortsetzt.", "resume" => $"„{name}“ druckt wieder.", _ => $"„{name}“ ist jetzt der Standarddrucker.",
    };

    // ---- Windows ----
    private const string Module = """
        if (-not (Get-Command Set-Printer -ErrorAction SilentlyContinue)) { throw 'Dafür braucht Windows die Druckverwaltung (ab Windows 8 und Server 2012).' }

        """;

    /// <summary>Die Treiber kommen seit 0.104.0 direkt vom Druckdienst. PowerShell braucht dafür mehrere Sekunden und springt nur ein, wenn das nicht klappt.</summary>
    [SupportedOSPlatform("windows")]
    private static async Task<PrinterDetailDto> InspectWindowsAsync(PrinterDto p, List<PrinterDto> all)
    {
        var others = all.Where(o => o.Port == p.Port && o.Name != p.Name).Select(o => o.Name).ToList();
        if (InstalledDrivers() is { Count: > 0 } drivers) return new(p, drivers, true, true, p.Address, others);
        var r = await PowerShellRunner.RunAsync(Module + "Get-PrinterDriver | ForEach-Object { $_.Name } | Sort-Object -Unique");
        return new(p, r.ExitCode == 0 ? r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(500).ToList() : [], true, true, p.Address, others,
            r.ExitCode == 0 ? null : r.Error);
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrinterDriversW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumPrinterDrivers(string? server, string? environment, int level, nint buffer, int size, out int needed, out int count);

    /// <summary>Installierte Druckertreiber für die Bauart dieses Geräts, null = der Druckdienst gibt keine Auskunft.</summary>
    [SupportedOSPlatform("windows")]
    private static List<string>? InstalledDrivers()
    {
        // Kommt genau dazwischen ein Treiber dazu, reicht der Platz nicht mehr. Dann einmal neu fragen.
        for (var i = 0; i < 3; i++)
        {
            EnumPrinterDrivers(null, null, 1, 0, 0, out var size, out _);
            if (size <= 0) return null;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                // DRIVER_INFO_1 besteht nur aus dem Zeiger auf den Namen.
                if (EnumPrinterDrivers(null, null, 1, buffer, size, out _, out var count))
                    return [.. Enumerable.Range(0, count).Select(n => Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, n * nint.Size))).OfType<string>().Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).Take(500)];
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    // Reihenfolge: erst alles, was scheitern kann, der neue Name zuletzt. Der alte Anschluss geht erst weg, wenn der Drucker am neuen hängt.
    private const string SaveScript = Module + """
        $old = $env:BASTION_ARG_OLD; $name = $env:BASTION_ARG_NAME; $address = $env:BASTION_ARG_ADDRESS
        $p = Get-Printer | Where-Object { $_.Name -eq $old } | Select-Object -First 1
        if (-not $p) { throw 'Den Drucker gibt es nicht mehr.' }
        $was = $p.PortName
        $change = @{}
        if ($address) {
          $port = 'IP_' + $address
          $have = Get-PrinterPort | Where-Object { $_.Name -eq $port } | Select-Object -First 1
          if ($have -and $have.PrinterHostAddress -ne $address) { $port = 'IP_' + $address + '_Bastion'; $have = Get-PrinterPort | Where-Object { $_.Name -eq $port } | Select-Object -First 1 }
          if (-not $have) {
            $number = (Get-PrinterPort | Where-Object { $_.Name -eq $was } | Select-Object -First 1).PortNumber
            if ($number) { Add-PrinterPort -Name $port -PrinterHostAddress $address -PortNumber $number } else { Add-PrinterPort -Name $port -PrinterHostAddress $address }
          }
          if ($port -ne $was) { $change.PortName = $port }
        }
        if ($env:BASTION_ARG_DRIVER -and $env:BASTION_ARG_DRIVER -ne $p.DriverName) { $change.DriverName = $env:BASTION_ARG_DRIVER }
        if ([string]$p.Location -ne [string]$env:BASTION_ARG_LOCATION) { $change.Location = [string]$env:BASTION_ARG_LOCATION }
        if ([string]$p.Comment -ne [string]$env:BASTION_ARG_COMMENT) { $change.Comment = [string]$env:BASTION_ARG_COMMENT }
        $shared = $env:BASTION_ARG_SHARED -eq '1'
        if ($shared -and (-not $p.Shared -or $p.ShareName -cne $env:BASTION_ARG_SHARE)) { $change.Shared = $true; $change.ShareName = $env:BASTION_ARG_SHARE }
        if (-not $shared -and $p.Shared) { $change.Shared = $false }
        if ($change.Count) { Set-Printer -Name $p.Name @change }
        if ($p.Name -cne $name) { Rename-Printer -Name $p.Name -NewName $name }
        if ($change.PortName -and -not (Get-Printer | Where-Object { $_.PortName -eq $was })) {
          $gone = Get-PrinterPort | Where-Object { $_.Name -eq $was } | Select-Object -First 1
          if ($gone -and $gone.PrinterHostAddress) { try { Remove-PrinterPort -Name $was; 'port' } catch { } }
        }
        """;

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> SaveWindowsAsync(PrinterOrder o, PrinterDto now)
    {
        var address = o.Address is { Length: > 0 } a && !a.Equals(now.Address, StringComparison.OrdinalIgnoreCase) ? a : "";
        var r = await PowerShellRunner.RunAsync(SaveScript, new Dictionary<string, string>
        {
            ["old"] = now.Name, ["name"] = o.Name, ["address"] = address, ["driver"] = o.Driver ?? "", ["location"] = o.Location ?? "", ["comment"] = o.Comment ?? "", ["shared"] = o.Shared ? "1" : "0", ["share"] = o.ShareName ?? "",
        }, TimeSpan.FromMinutes(2));
        return r.ExitCode == 0 ? new(true, $"Drucker „{o.Name}“ geändert{(address.Length > 0 ? $", er druckt jetzt über {address}" : "")}{(r.Output.Contains("port", StringComparison.Ordinal) ? ". Der alte Anschluss ist entfernt" : "")}.")
            : new(false, r.Error.Length > 0 ? r.Error : "Windows hat einen Fehler gemeldet.");
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> SimpleWindowsAsync(string op, PrinterDto p)
    {
        // Die Werte stehen nie im Skript, nur in der Umgebung.
        var script = op == "delete" ? Module + """
            $p = Get-Printer | Where-Object { $_.Name -eq $env:BASTION_ARG_NAME } | Select-Object -First 1
            if ($p) {
              Remove-Printer -Name $p.Name
              if (-not (Get-Printer | Where-Object { $_.PortName -eq $p.PortName })) {
                $port = Get-PrinterPort | Where-Object { $_.Name -eq $p.PortName } | Select-Object -First 1
                if ($port -and $port.PrinterHostAddress) { try { Remove-PrinterPort -Name $port.Name } catch { } }
              }
            }
            """ : """
            $p = Get-CimInstance Win32_Printer | Where-Object { $_.Name -eq $env:BASTION_ARG_NAME } | Select-Object -First 1
            if (-not $p) { throw 'Den Drucker gibt es nicht mehr.' }
            $r = Invoke-CimMethod -InputObject $p -MethodName $env:BASTION_ARG_METHOD
            if ($r.ReturnValue -eq 5) { throw 'Windows verweigert den Zugriff auf diesen Drucker.' }
            if ($r.ReturnValue -ne 0) { throw ('Der Drucker meldet Fehler ' + $r.ReturnValue + '.') }
            """;
        var method = op switch { "test" => "PrintTestPage", "purge" => "CancelAllJobs", "pause" => "Pause", _ => "Resume" };
        var r = await PowerShellRunner.RunAsync(script, new Dictionary<string, string> { ["name"] = p.Name, ["method"] = method }, TimeSpan.FromMinutes(2));
        return r.ExitCode == 0 ? new(true, Done(op, p.Name)) : new(false, r.Error.Length > 0 ? r.Error : "Windows hat einen Fehler gemeldet.");
    }

    /// <summary>Für alle Angemeldeten. Windows liest den Wert beim nächsten Start eines Programms, und sein eigenes „Standarddrucker verwalten“ muss dafür aus sein.</summary>
    [SupportedOSPlatform("windows")]
    private static AgentActionResult DefaultWindows(PrinterDto p)
    {
        var people = new List<string>();
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(UserHives.IsPerson))
        {
            using var devices = Registry.Users.OpenSubKey($@"{sid}\Software\Microsoft\Windows NT\CurrentVersion\Devices");
            // „winspool,Ne01:“ vergibt Windows je Benutzer. Fehlt der Drucker dort, kennt ihn dieser Benutzer nicht.
            if (devices?.GetValue(p.Name) is not string device) continue;
            using var key = Registry.Users.OpenSubKey($@"{sid}\Software\Microsoft\Windows NT\CurrentVersion\Windows", writable: true);
            if (key is null) continue;
            key.SetValue("LegacyDefaultPrinterMode", 1, RegistryValueKind.DWord);
            key.SetValue("Device", $"{p.Name},{device}", RegistryValueKind.String);
            people.Add(UserHives.AccountName(sid));
        }
        return people.Count > 0 ? new(true, $"„{p.Name}“ ist jetzt der Standarddrucker für {string.Join(", ", people)}. Offene Programme übernehmen das nach einem Neustart des Programms.")
            : new(false, "Den Standarddrucker merkt sich Windows je Benutzer, und gerade ist niemand angemeldet, der diesen Drucker hat.");
    }

    // ---- CUPS ----
    private static readonly string Admin = OperatingSystem.IsMacOS() ? "/usr/sbin/lpadmin" : File.Exists("/usr/sbin/lpadmin") ? "/usr/sbin/lpadmin" : "/usr/bin/lpadmin";
    private static string Tool(string name) => File.Exists("/usr/sbin/" + name) ? "/usr/sbin/" + name : "/usr/bin/" + name;

    private static PrinterDetailDto InspectCups(PrinterDto p) => new(p, [], false, true, Host(p.Port), [], "Name und Treiber lassen sich unter Linux und auf dem Mac nur ändern, indem man den Drucker neu einrichtet.");

    /// <summary>„ipp://192.0.2.20:631/ipp/print“ → 192.0.2.20, null bei USB und anderem.</summary>
    internal static string? Host(string? uri)
        => uri is not null && Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "ipp" or "ipps" or "http" or "https" or "socket" or "lpd" && u.Host.Length > 0 && !u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !u.Host.Contains("._", StringComparison.Ordinal) ? u.Host.Trim('[', ']') : null;

    internal static string WithHost(string uri, string host)
    {
        var start = uri.IndexOf("://", StringComparison.Ordinal) + 3;
        var end = uri.IndexOfAny(['/', '?'], start);
        if (end < 0) end = uri.Length;
        var part = uri[start..end];
        var at = part.LastIndexOf('@') + 1;
        var bracket = part.IndexOf(']', at);
        var colon = part.IndexOf(':', bracket < 0 ? at : bracket);
        return uri[..(start + at)] + (host.Contains(':') ? $"[{host}]" : host) + (colon < 0 ? "" : part[colon..]) + uri[end..];
    }

    private static AgentActionResult SaveCups(PrinterOrder o, PrinterDto now)
    {
        if (o.Name != o.Old) return new(false, "CUPS kann einen Drucker nicht umbenennen.");
        var args = new List<string> { "-p", now.Name, "-D", o.Comment ?? "", "-L", o.Location ?? "", "-o", "printer-is-shared=" + (o.Shared ? "true" : "false") };
        if (o.Address is { Length: > 0 } address && Host(now.Port) is { } host && !address.Equals(host, StringComparison.OrdinalIgnoreCase))
        {
            // In der vollen Adresse können Anmeldedaten stehen, die der Agent nicht meldet. Sie bleiben erhalten.
            var full = SystemTool.Run("/usr/bin/lpstat", "-v", now.Name).Split('\n').FirstOrDefault(l => l.StartsWith("device for ", StringComparison.Ordinal))?.Split(": ", 2) is [_, var uri] ? uri.Trim() : now.Port!;
            args.AddRange(["-v", WithHost(full, address)]);
        }
        var (code, output) = LocalUserActions.Run(Admin, [.. args], null);
        return code == 0 ? new(true, $"Drucker „{o.Name}“ geändert.") : new(false, $"CUPS meldet: {output.Trim()}");
    }

    private static AgentActionResult SimpleCups(string op, PrinterDto p)
    {
        string? page = null;
        if (op == "test")
        {
            page = new[] { "/usr/share/cups/data/default-testpage.pdf", "/usr/share/cups/data/testprint", "/System/Library/Frameworks/ApplicationServices.framework/Versions/A/Frameworks/PrintCore.framework/Versions/A/Resources/PrinterTestPage.pdf" }.FirstOrDefault(File.Exists);
            if (page is null) return new(false, "Auf dem Gerät liegt keine Testseite von CUPS.");
        }
        var (file, args) = op switch
        {
            "delete" => (Admin, new[] { "-x", p.Name }),
            "default" => (Admin, ["-d", p.Name]),
            "test" => ("/usr/bin/lp", ["-d", p.Name, "-t", "Bastion Testseite", page!]),
            "purge" => (Tool("cancel"), ["-a", p.Name]),
            "pause" => (Tool("cupsdisable"), [p.Name]),
            _ => (Tool("cupsenable"), [p.Name]),
        };
        var (code, output) = LocalUserActions.Run(file, args, null);
        return code == 0 ? new(true, Done(op, p.Name)) : new(false, $"CUPS meldet: {output.Trim()}");
    }
}
