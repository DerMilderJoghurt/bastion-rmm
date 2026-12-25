using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Hyper-V: VMs auflisten, Details lesen, steuern und Prüfpunkte verwalten (Hyper-V-Modul per PowerShell).</summary>
public static class HyperVActions
{
    public static readonly string[] Ops = ["start", "stop", "shutdown", "pause", "resume", "save", "checkpoint", "restore", "deletecheckpoint"];
    public const int MaxCheckpointName = 100;

    private const string VmFunction = """
        Import-Module Hyper-V
        function Get-BastionVm($vm) {
            [pscustomobject]@{
                id = $vm.VMId.ToString(); name = $vm.Name; state = [string]$vm.State; cpu = [int]$vm.CPUUsage
                memoryAssigned = [long]$vm.MemoryAssigned; memoryDemand = [long]$vm.MemoryDemand
                uptime = [long]$vm.Uptime.TotalSeconds; checkpoints = @(Get-VMSnapshot -VM $vm -ErrorAction SilentlyContinue).Count
            }
        }
        """;

    private const string ListScript = VmFunction + """

        ConvertTo-Json -InputObject @(Get-VM | ForEach-Object { Get-BastionVm $_ }) -Compress
        """;

    private const string DetailScript = VmFunction + """

        $id = $env:BASTION_ARG_ID
        $vm = Get-VM -Id $id
        $kvp = @{}
        try {
            $cs = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "Name='$id'"
            $ex = Get-CimAssociatedInstance -InputObject $cs -ResultClassName Msvm_KvpExchangeComponent
            foreach ($item in $ex.GuestIntrinsicExchangeItems) {
                $x = [xml]$item
                $n = ($x.INSTANCE.PROPERTY | Where-Object NAME -eq 'Name').VALUE
                $d = ($x.INSTANCE.PROPERTY | Where-Object NAME -eq 'Data').VALUE
                if ($n) { $kvp[$n] = $d }
            }
        } catch { }
        $mem = Get-VMMemory -VM $vm
        $ints = @(Get-VMIntegrationService -VM $vm)
        $intOk = @($ints | Where-Object { $_.Enabled -and $_.PrimaryStatusDescription -eq 'OK' }).Count
        $net = @(Get-VMNetworkAdapter -VM $vm | ForEach-Object {
            $vlan = Get-VMNetworkAdapterVlan -VMNetworkAdapter $_ -ErrorAction SilentlyContinue
            [pscustomobject]@{ name = $_.Name; switch = $_.SwitchName; addresses = @($_.IPAddresses); mac = $_.MacAddress
                vlan = $(if ($vlan -and $vlan.OperationMode -eq 'Access') { [int]$vlan.AccessVlanId } else { $null }) }
        })
        $disks = @(Get-VMHardDiskDrive -VM $vm | ForEach-Object {
            $vhd = $null; try { $vhd = Get-VHD -Path $_.Path } catch { }
            [pscustomobject]@{ path = $_.Path; controller = "$($_.ControllerType) $($_.ControllerNumber):$($_.ControllerLocation)"
                type = $(if ($vhd) { [string]$vhd.VhdType } else { $null }); format = $(if ($vhd) { [string]$vhd.VhdFormat } else { $null })
                size = $(if ($vhd) { [long]$vhd.Size } else { 0 }); used = $(if ($vhd) { [long]$vhd.FileSize } else { 0 }) }
        })
        $cps = @(Get-VMSnapshot -VM $vm | Sort-Object CreationTime | ForEach-Object {
            [pscustomobject]@{ id = $_.Id.ToString(); name = $_.Name; created = $_.CreationTime.ToString('o'); parent = $_.ParentSnapshotName
                parentId = $(if ($_.ParentSnapshotId) { $_.ParentSnapshotId.ToString() } else { $null }); current = [bool]($vm.ParentSnapshotId -and $_.Id -eq $vm.ParentSnapshotId) }
        })
        [pscustomobject]@{
            vm = Get-BastionVm $vm; guestOs = $kvp['OSName']; guestName = $kvp['FullyQualifiedDomainName']
            generation = [int]$vm.Generation; version = [string]$vm.Version
            integration = "$intOk von $($ints.Count) aktiv"; autoStart = [string]$vm.AutomaticStartAction
            processors = [int]$vm.ProcessorCount; memoryStartup = [long]$mem.Startup; dynamicMemory = [bool]$mem.DynamicMemoryEnabled
            memoryMin = [long]$mem.Minimum; memoryMax = [long]$mem.Maximum
            network = $net; disks = $disks; checkpoints = $cps
        } | ConvertTo-Json -Depth 5 -Compress
        """;

    private const string ActionScript = """
        Import-Module Hyper-V
        $vm = Get-VM -Id $env:BASTION_ARG_ID
        switch ($env:BASTION_ARG_OP) {
            'start'    { Start-VM -VM $vm }
            'stop'     { Stop-VM -VM $vm -TurnOff -Force }
            'shutdown' { Stop-VM -VM $vm -Force }
            'pause'    { Suspend-VM -VM $vm }
            'resume'   { Resume-VM -VM $vm }
            'save'     { Save-VM -VM $vm }
            'checkpoint' { Checkpoint-VM -VM $vm -SnapshotName $env:BASTION_ARG_NAME }
            'restore'  { Get-VMSnapshot -VM $vm | Where-Object { $_.Id.ToString() -eq $env:BASTION_ARG_CHECKPOINT } | Restore-VMSnapshot -Confirm:$false }
            'deletecheckpoint' { Get-VMSnapshot -VM $vm | Where-Object { $_.Id.ToString() -eq $env:BASTION_ARG_CHECKPOINT } | Remove-VMSnapshot -Confirm:$false }
        }
        $vm.Name
        """;

    private static AgentActionResult NotWindows => new(false, "Hyper-V gibt es nur unter Windows.");

    public static async Task<AgentActionResult> ListAsync()
    {
        if (!OperatingSystem.IsWindows()) return NotWindows;
        var r = await PowerShellRunner.RunAsync(ListScript);
        if (r.ExitCode != 0) return new AgentActionResult(false, Fail(r));
        var list = (JsonSerializer.Deserialize<List<RawVm>>(Empty(r.Output, "[]"), JsonSerializerOptions.Web) ?? []).Select(Map).ToList();
        return new AgentActionResult(true, $"{list.Count} VMs", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
    }

    public static async Task<AgentActionResult> DetailAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows()) return NotWindows;
        if (!TryId(args, "id", out var id)) return new AgentActionResult(false, "Ungültige VM.");
        var r = await PowerShellRunner.RunAsync(DetailScript, new Dictionary<string, string> { ["id"] = id });
        if (r.ExitCode != 0) return new AgentActionResult(false, Fail(r));
        var detail = ParseDetail(r.Output);
        return detail is null ? new AgentActionResult(false, "Die VM-Details waren nicht lesbar.")
            : new AgentActionResult(true, detail.Vm.Name, JsonSerializer.Serialize(detail, JsonSerializerOptions.Web));
    }

    public static async Task<AgentActionResult> ActionAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows()) return NotWindows;
        var error = Validate(args, out var env);
        if (error is not null) return new AgentActionResult(false, error);
        var r = await PowerShellRunner.RunAsync(ActionScript, env, TimeSpan.FromMinutes(5));
        if (r.ExitCode != 0) return new AgentActionResult(false, Fail(r));
        var name = r.Output.Split('\n').LastOrDefault()?.Trim() ?? "VM";
        return new AgentActionResult(true, env["op"] switch
        {
            "start" => $"„{name}“ gestartet.",
            "stop" => $"„{name}“ ausgeschaltet.",
            "shutdown" => $"„{name}“ heruntergefahren.",
            "pause" => $"„{name}“ angehalten.",
            "resume" => $"„{name}“ fortgesetzt.",
            "save" => $"Zustand von „{name}“ gespeichert.",
            "checkpoint" => $"Prüfpunkt „{env["name"]}“ für „{name}“ angelegt.",
            "restore" => $"„{name}“ auf den Prüfpunkt zurückgesetzt.",
            _ => $"Prüfpunkt von „{name}“ gelöscht.",
        });
    }

    /// <summary>
    /// VM-Konsole: vmconnect.exe in der Sitzung am Bildschirm starten (als SYSTEM, sichtbar). Der Techniker sieht sie
    /// anschließend über die Fernwartung.
    /// </summary>
    public static AgentActionResult Console(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows()) return NotWindows;
        if (!TryId(args, "id", out var id)) return new AgentActionResult(false, "Ungültige VM.");
        var exe = Path.Combine(Environment.SystemDirectory, "vmconnect.exe");
        if (!File.Exists(exe)) return new AgentActionResult(false, "vmconnect.exe fehlt (Hyper-V-Verwaltungstools sind nicht installiert).");
        try
        {
            Remote.Windows.WindowsSessionLauncher.StartVisible(exe, $"\"{exe}\" localhost -G {id}");
            return new AgentActionResult(true, "Die VM-Konsole ist auf dem Host geöffnet. Die Fernwartung zeigt sie.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new AgentActionResult(false, "Die VM-Konsole ließ sich nicht starten: " + ex.Message);
        }
    }

    /// <summary>Prüft die Werte aus dem Browser; ins Skript gelangen sie nur als Umgebungsvariablen.</summary>
    internal static string? Validate(IReadOnlyDictionary<string, string> args, out Dictionary<string, string> env)
    {
        env = [];
        if (!TryId(args, "id", out var id)) return "Ungültige VM.";
        var op = args.TryGetValue("op", out var o) ? o : "";
        if (!Ops.Contains(op)) return "Unbekannte Aktion.";
        env["id"] = id; env["op"] = op;
        if (op == "checkpoint")
        {
            var name = (args.TryGetValue("name", out var n) ? n : "").Trim();
            if (name.Length == 0) name = "Bastion " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            if (name.Length > MaxCheckpointName || name.Any(char.IsControl)) return "Der Name des Prüfpunkts ist ungültig.";
            env["name"] = name;
        }
        if (op is "restore" or "deletecheckpoint")
        {
            if (!TryId(args, "checkpoint", out var cp)) return "Ungültiger Prüfpunkt.";
            env["checkpoint"] = cp;
        }
        return null;
    }

    private static bool TryId(IReadOnlyDictionary<string, string> args, string key, out string id)
    {
        id = "";
        if (!args.TryGetValue(key, out var v) || !Guid.TryParse(v, out var g)) return false;
        id = g.ToString("D");
        return true;
    }

    internal static VmDetailDto? ParseDetail(string json)
    {
        var raw = JsonSerializer.Deserialize<RawDetail>(Empty(json, "null"), JsonSerializerOptions.Web);
        if (raw?.Vm is null) return null;
        return new VmDetailDto(Map(raw.Vm), Blank(raw.GuestOs), Blank(raw.GuestName), raw.Generation, Blank(raw.Version), Blank(raw.Integration),
            AutoStart(raw.AutoStart), raw.Processors, raw.MemoryStartup, raw.DynamicMemory, raw.MemoryMin, raw.MemoryMax,
            (raw.Network ?? []).Select(n => new VmNetworkDto(n.Name ?? "Netzwerkkarte", Blank(n.Switch), n.Addresses ?? [], FormatMac(n.Mac), n.Vlan)).ToList(),
            (raw.Disks ?? []).Select(d => new VmDiskDto(d.Path ?? "", d.Controller ?? "", Blank(d.Type), Blank(d.Format), d.Size, d.Used)).ToList(),
            (raw.Checkpoints ?? []).Select(c => new VmCheckpointDto(c.Id ?? "", c.Name ?? "", DateTimeOffset.TryParse(c.Created, out var t) ? t : null, Blank(c.Parent), Blank(c.ParentId), c.Current)).ToList());
    }

    internal static VmDto Map(RawVm v) => new(v.Id ?? "", v.Name ?? "", v.State switch
    {
        "Running" => "running",
        "Off" => "off",
        "Paused" => "paused",
        "Saved" => "saved",
        "Starting" => "starting",
        "Stopping" or "Saving" or "Pausing" or "Resetting" => "stopping",
        _ => "other",
    }, v.Cpu, v.MemoryAssigned, v.MemoryDemand, v.Uptime, v.Checkpoints);

    private static string? AutoStart(string? s) => s switch
    {
        "Nothing" => "Nichts",
        "StartIfRunning" => "Starten, wenn zuvor gelaufen",
        "Start" => "Immer starten",
        _ => Blank(s),
    };

    private static string? FormatMac(string? mac) => mac is { Length: 12 } ? string.Join(':', Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2))) : Blank(mac);
    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Empty(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;
    private static string Fail(PowerShellRunner.Result r) => r.Error.Length > 0 ? r.Error : "Hyper-V hat einen Fehler gemeldet.";

    internal sealed record RawVm(string? Id, string? Name, string? State, int Cpu, long MemoryAssigned, long MemoryDemand, long Uptime, int Checkpoints);
    private sealed record RawNet(string? Name, string? Switch, List<string>? Addresses, string? Mac, int? Vlan);
    private sealed record RawDisk(string? Path, string? Controller, string? Type, string? Format, long Size, long Used);
    private sealed record RawCheckpoint(string? Id, string? Name, string? Created, string? Parent, string? ParentId, bool Current);
    private sealed record RawDetail(RawVm? Vm, string? GuestOs, string? GuestName, int Generation, string? Version, string? Integration, string? AutoStart,
        int Processors, long MemoryStartup, bool DynamicMemory, long MemoryMin, long MemoryMax, List<RawNet>? Network, List<RawDisk>? Disks, List<RawCheckpoint>? Checkpoints);
}
