using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    public const string TagServices = "Serverrollen am Gerät";

    /// <summary>Entsteht aus <see cref="ServerServices"/>: je Dienst der Stand und jede Aktion mit ihren Angaben. Ein neuer Dienst ist damit von selbst in API und MCP.</summary>
    private static IEnumerable<Operation> ForServerServices()
    {
        foreach (var s in ServerServices.All)
        {
            yield return OnDevice("GET", $"/roles/{s.Key}", $"{s.Key}_state", TagServices, $"{s.Title} · Stand mit Hinweisen und allen Tabellen", "ServerService").Needs(ServiceRights.View(s.Key)).With("service", s.Key).Optional("refresh")
                .About("refresh", "true fragt das Gerät, sonst kommt der gespeicherte Stand.").Hint(s.Text);
            foreach (var o in s.AllOps.Where(o => !o.Inner || o.Query)) yield return Of(s, o);
        }
        // Ein ESXi-Host hat keinen Agent und steht deshalb bei den Netzwerkgeräten.
        var v = ServerServices.Vmware;
        yield return OnVmware("GET", "", "vmware_state", "VMware · Stand eines ESXi-Hosts oder vCenters mit VMs, Snapshots, Datenspeichern und Alarmen", "ServerService").Needs(P.SrvVmwareView).Needs(ServiceRights.View(v.Key)).Optional("refresh")
            .About("refresh", "true fragt das Gerät, sonst kommt der gespeicherte Stand.").Hint(v.Text);
        foreach (var o in v.AllOps.Where(o => !o.Inner || o.Query)) yield return Of(v, o, OnVmware("POST", "/" + o.Key.Replace('.', '/'), $"{v.Key}_{o.Key.Replace('.', '_')}", v.Name(o), "ServerService"));
        yield return OnVmware("GET", "/report", "vmware_report", "VMware · Ob Bastion die Alarme meldet", "Report").Needs(P.ChecksView);
        yield return OnVmware("PUT", "/report", "vmware_set_report", "VMware · Alarme in Bastion melden", "Report").Needs(P.ChecksEditChange).Require("on").OneOf("level", "red", "both").About("level", "red = nur rote Alarme, both = auch gelbe.")
            .About("minutes", "Erst melden, wenn der Alarm so viele Minuten ansteht.").About("skip", "true = bestätigte Alarme nicht melden.").About("all", "true = für alles unter dem vCenter, false = nur für diesen Host.").Hint("Dahinter steckt der Check „VMware-Alarme“.");
    }

    private static Operation OnVmware(string method, string path, string id, string summary, string handler) => Page(method, "/network-devices/{id}/vmware" + path, id, TagServices, summary, "/NetDevices/Vmware", handler);

    private static Operation Of(ServerService s, ServiceOp o, Operation? at = null)
    {
        // Manche Aktionen heißen bei zwei Tabellen gleich, der Schlüssel nie.
        var op = (at ?? PageVia("POST", o.Query ? "GET" : "POST", $"/devices/{{id}}/roles/{s.Key}/{o.Key.Replace('.', '/')}", $"{s.Key}_{o.Key.Replace('.', '_')}", TagServices, s.Name(o), Device, "ServerService").With("service", s.Key))
            .Needs(ServiceRights.For(s, o)).With("op", o.Key).Hide("values");
        if (o.Table.Length > 0 && !o.Create) op.Lines("rows").Require("rows").About("rows", $"„id“ der Einträge aus „{o.Table}“, wie sie {s.Key}_state liefert.");
        else op.Hide("rows");
        foreach (var f in o.Fields)
        {
            op.Field<string>(f.Key, f.Required && f.When.Length == 0);
            op.About(f.Key, f.Hint.Length > 0 ? $"{f.Title} · {f.Hint}" : f.Title);
            if (f.Type == "bool") op.OneOf(f.Key, "0", "1");
            if (f.Choices is { } choices) op.OneOf(f.Key, [.. choices.Select(c => c.Key)]);
        }
        var note = string.Join(" · ", new[] { o.Text, o.Warn }.Where(t => t.Length > 0));
        if (note.Length > 0) op.Hint(note);
        return o.Danger ? op.Risky() : op;
    }
}
