using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Proxmox VE über pvesh (der Agent läuft als root auf dem Host; ab 0.22.0).</summary>
public static partial class ProxmoxActions
{
    public static readonly string[] Ops = ["start", "shutdown", "stop", "reboot", "suspend", "resume", "snapshot", "rollback", "delsnapshot"];

    [GeneratedRegex(@"^(qemu|lxc)/(\d{1,9})$")]
    private static partial Regex IdPattern();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-]{0,62}$")]
    private static partial Regex NodePattern();
    /// <summary>Proxmox erlaubt für Snapshots: Buchstabe am Anfang, dann Buchstaben, Ziffern, _ und -.</summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_\-]{1,39}$")]
    private static partial Regex SnapPattern();

    private const string Pvesh = "/usr/bin/pvesh";

    private static async Task<(int Code, string Output, string Error)> RunAsync(params string[] args)
        => await RunAsync(TimeSpan.FromSeconds(38), args);

    private static async Task<(int Code, string Output, string Error)> RunAsync(TimeSpan timeout, string[] args)
    {
        var psi = new ProcessStartInfo(Pvesh) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        using var p = VerboseLog.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (-1, "", "pvesh hat nicht rechtzeitig geantwortet."); }
        return (p.ExitCode, await output, (await error).Trim());
    }

    private sealed record Resource(string? Id, string? Type, int Vmid, string? Name, string? Node, string? Status, double Cpu, int Maxcpu,
        long Mem, long Maxmem, long Maxdisk, long Uptime, int Template, string? Lock, string? Tags, string? Hastate);

    public static async Task<AgentActionResult> ListAsync()
    {
        if (!File.Exists(Pvesh)) return new AgentActionResult(false, "Dieses Gerät ist kein Proxmox-VE-Host.");
        var (code, output, error) = await RunAsync("get", "/cluster/resources", "--type", "vm", "--output-format", "json");
        if (code != 0) return new AgentActionResult(false, error.Length > 0 ? error : "pvesh meldet einen Fehler.");
        var list = ParseResources(output).Select(g => g with { Snapshots = ProxmoxFiles.Config(g.Node, g.Id)?.Snapshots }).ToList();
        var json = JsonSerializer.Serialize(list, JsonSerializerOptions.Web);
        return json.Length > AgentActions.MaxOutputChars
            ? new AgentActionResult(false, $"Zu viele Gäste ({list.Count}) für eine Antwort.")
            : new AgentActionResult(true, $"{list.Count} Gäste", json);
    }

    internal static List<PveGuestDto> ParseResources(string json)
        => (JsonSerializer.Deserialize<List<Resource>>(json, JsonSerializerOptions.Web) ?? [])
            .Where(r => r.Type is "qemu" or "lxc" && r.Node is not null)
            .Select(r => new PveGuestDto($"{r.Type}/{r.Vmid}", r.Vmid, r.Type!, r.Name ?? $"{r.Type} {r.Vmid}", r.Node!, r.Status ?? "unknown",
                Math.Round(r.Cpu * 100, 1), r.Maxcpu, r.Mem, r.Maxmem, r.Maxdisk, r.Uptime, r.Template == 1, r.Lock, r.Tags))
            .OrderBy(g => g.VmId).ToList();

    private sealed record Snap(string? Name, string? Description, long? Snaptime, string? Parent, int? Vmstate);

    internal static string? Validate(IReadOnlyDictionary<string, string> args, out string id, out string node)
    {
        id = args.TryGetValue("id", out var i) ? i : "";
        node = args.TryGetValue("node", out var n) ? n : "";
        if (!IdPattern().IsMatch(id)) return "Ungültiger Gast.";
        if (!NodePattern().IsMatch(node)) return "Ungültiger Knoten.";
        return null;
    }

    public static async Task<AgentActionResult> SnapshotsAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Validate(args, out var id, out var node) is { } err) return new AgentActionResult(false, err);
        if (!File.Exists(Pvesh)) return new AgentActionResult(false, "Dieses Gerät ist kein Proxmox-VE-Host.");
        var (code, output, error) = await RunAsync("get", $"/nodes/{node}/{id}/snapshot", "--output-format", "json");
        if (code != 0) return new AgentActionResult(false, error.Length > 0 ? error : "pvesh meldet einen Fehler.");
        return new AgentActionResult(true, "Snapshots", JsonSerializer.Serialize(ParseSnapshots(output), JsonSerializerOptions.Web));
    }

    internal static List<PveSnapshotDto> ParseSnapshots(string json)
    {
        var all = JsonSerializer.Deserialize<List<Snap>>(json, JsonSerializerOptions.Web) ?? [];
        // „current“ ist kein Snapshot, sondern der laufende Stand. Sein Vorgänger sagt, wo man gerade ist.
        var here = all.FirstOrDefault(s => s.Name == "current")?.Parent;
        return all.Where(s => s.Name is not null and not "current")
            .Select(s => new PveSnapshotDto(s.Name!, string.IsNullOrWhiteSpace(s.Description) ? null : s.Description.Trim(),
                s.Snaptime is > 0 ? DateTimeOffset.FromUnixTimeSeconds(s.Snaptime.Value) : null, s.Parent, s.Vmstate == 1, s.Name == here))
            .OrderByDescending(s => s.Time).ToList();
    }

    /// <summary>Prüft die Werte und baut die pvesh-Argumente. Gibt eine Fehlermeldung zurück oder null.</summary>
    internal static string? Build(IReadOnlyDictionary<string, string> args, DateTimeOffset now, out string[] pvesh, out string done)
    {
        pvesh = []; done = "";
        if (Validate(args, out var id, out var node) is { } err) return err;
        var op = args.TryGetValue("op", out var o) ? o : "";
        if (!Ops.Contains(op)) return "Unbekannte Aktion.";
        // LXC kennt seit PVE 7 ebenfalls suspend/resume (einfrieren), reboot und shutdown.
        var basePath = $"/nodes/{node}/{id}";
        var name = args.TryGetValue("name", out var n) ? n.Trim() : "";
        switch (op)
        {
            case "snapshot":
                if (name.Length == 0) name = "bastion_" + now.ToString("yyyyMMdd_HHmm");
                if (!SnapPattern().IsMatch(name)) return "Ungültiger Name. Erlaubt sind Buchstaben, Ziffern, _ und -, am Anfang ein Buchstabe (2 bis 40 Zeichen).";
                var desc = args.TryGetValue("description", out var d) ? d.Trim() : "";
                if (desc.Length > 200 || desc.Any(char.IsControl)) return "Ungültige Beschreibung.";
                pvesh = ["create", basePath + "/snapshot", "--snapname", name, .. desc.Length > 0 ? new[] { "--description", desc } : []];
                done = $"Snapshot „{name}“ wird angelegt.";
                return null;
            case "rollback" or "delsnapshot":
                if (!SnapPattern().IsMatch(name)) return "Ungültiger Snapshot.";
                pvesh = op == "rollback" ? ["create", $"{basePath}/snapshot/{name}/rollback"] : ["delete", $"{basePath}/snapshot/{name}"];
                done = op == "rollback" ? $"Auf Snapshot „{name}“ zurückgesetzt." : $"Snapshot „{name}“ wird gelöscht.";
                return null;
            default:
                pvesh = ["create", $"{basePath}/status/{op}"];
                done = op switch
                {
                    "start" => "Gast wird gestartet.", "shutdown" => "Gast wird heruntergefahren.", "stop" => "Gast wird ausgeschaltet.",
                    "reboot" => "Gast wird neu gestartet.", "suspend" => "Gast wird angehalten.", _ => "Gast wird fortgesetzt.",
                };
                return null;
        }
    }

    public static async Task<AgentActionResult> ActionAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Build(args, DateTimeOffset.Now, out var pvesh, out var done) is { } err) return new AgentActionResult(false, err);
        if (!File.Exists(Pvesh)) return new AgentActionResult(false, "Dieses Gerät ist kein Proxmox-VE-Host.");
        var (code, _, error) = await RunAsync(pvesh);
        return code == 0 ? new AgentActionResult(true, done) : new AgentActionResult(false, error.Length > 0 ? error : "pvesh meldet einen Fehler.");
    }
}
