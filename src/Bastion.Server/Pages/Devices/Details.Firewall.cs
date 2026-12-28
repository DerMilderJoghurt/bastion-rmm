using Bastion.Server.Agents;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Reiter „Firewall“ (ab 0.68.0).</summary>
public sealed partial class DetailsModel
{
    public async Task<IActionResult> OnGetFirewallAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.FirewallView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.Firewall, ct);
    }

    public static string FirewallRight(string? op) => op switch { "profile" => Permissions.FirewallManageSwitch, "delete" => Permissions.FirewallManageDelete, _ => Permissions.FirewallManageRules };

    /// <summary>Was der Agent bei der jeweiligen Aktion wissen muss. Geprüft wird am Gerät, nur dort steht der aktuelle Stand.</summary>
    private static string[]? FirewallFields(string? op) => op switch
    {
        "profile" => ["profile", "on"],
        "rule" => ["id", "on"],
        "delete" => ["id"],
        "add" => ["name", "dir", "action", "scopes", "protocol", "port", "program", "remote"],
        "edit" => ["id", "name", "dir", "action", "scopes", "protocol", "port", "program", "remote"],
        _ => null,
    };

    public async Task<IActionResult> OnPostFirewallAsync(Guid id, string? op, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, FirewallRight(op), track: false, ct);
        if (agent is null) return denied!;
        if (FirewallFields(op) is not { } fields) return BadRequest();
        // „id“ ist in der Adresse schon die Geräte-Id, ein gleichnamiges Formularfeld würde sie überdecken.
        var args = fields.ToDictionary(f => f, f => Request.Form[f == "id" ? "rule" : f].ToString());
        if (args.Values.Any(v => v.Length > 4000)) return BadRequest();
        args["op"] = op!;
        // Der Name im Protokoll kommt aus dem gespeicherten Stand, nicht vom Browser.
        var before = FirewallDto.Parse((await SnapshotStore.LoadAsync(db, agent, AgentActions.Firewall, ct)).Json);
        var result = await deviceActions.RunAsync(agent, FirewallRight(op), AgentActions.FirewallAction, args, "firewall." + op, FirewallDetails(args, before), ct);
        // Die Antwort enthält den neuen Stand, der Reiter zeigt ihn danach ohne neue Abfrage.
        if (result.Ok && !result.Queued()) await StoreAsync(agent, AgentActions.Firewall, result.Output, ct);
        return Json(result with { Output = null }, null);
    }

    public static string FirewallProfileName(string key) => key switch
    {
        "domain" => "Domäne", "private" => "Privat", "public" => "Öffentlich", "all" => "Firewall", _ => key,
    };

    internal static string FirewallDetails(IReadOnlyDictionary<string, string> args, FirewallDto? before)
    {
        string Arg(string key) => args.GetValueOrDefault(key)?.Trim() ?? "";
        var on = Arg("on") == "1" ? "ein" : "aus";
        var old = before?.Rules.FirstOrDefault(r => r.Id == Arg("id"));
        switch (Arg("op"))
        {
            case "profile": return $"{FirewallProfileName(Short(Arg("profile")))}: {on}";
            case "rule": return $"{Short(old?.Name ?? Arg("id"))}: {on}";
            case "delete": return Short(old?.Name ?? Arg("id"));
        }
        var text = $"{Short(Arg("name") is { Length: > 0 } name ? name : old?.Name ?? Arg("program"))}: {(Arg("dir") == "out" ? "ausgehend" : "eingehend")} {(Arg("action") == "block" ? "blockieren" : "zulassen")}";
        if (Arg("protocol") is { Length: > 0 } protocol) text += $", {Short(protocol)}";
        if (Arg("port") is { Length: > 0 } port) text += $", Port {Short(port)}";
        if (Arg("program") is { Length: > 0 } program) text += $", {Short(program)}";
        text += Arg("remote") is { Length: > 0 } remote ? $", Gegenstelle {Short(remote)}" : ", alle Gegenstellen";
        if (Arg("scopes") is { Length: > 0 } scopes) text += $", {string.Join(", ", scopes.Split(',').Select(s => FirewallProfileName(Short(s))))}";
        return text;
    }
}
