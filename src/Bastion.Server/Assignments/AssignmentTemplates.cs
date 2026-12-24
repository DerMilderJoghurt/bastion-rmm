namespace Bastion.Server.Assignments;

/// <summary>Vorlage im Dialog „Neue Zuweisung“ (ab 0.70.2). Sie füllt nur die Bedingungen, danach ist es eine ganz normale Zuweisung.</summary>
public sealed record AssignmentTemplate(string Key, string Name, string Hint, FilterNode Filter)
{
    private static FilterNode Is(string field, string value, string cmp = "eq") => new() { Field = field, Cmp = cmp, Value = value };
    private static FilterNode All(params FilterNode[] items) => new() { Op = "and", Items = [.. items] };

    public static readonly IReadOnlyList<AssignmentTemplate> List =
    [
        new("empty", "Leer", "Ohne Bedingungen anfangen", All()),
        new("windows-server", "Alle Windows-Server", "Geräteklasse Server und Windows", All(Is("class", "Server"), Is("os", "Windows", "contains"))),
        new("linux-server", "Alle Linux-Server", "Geräteklassen Linux und Server", All(Is("class", "Linux"), Is("class", "Server"))),
        new("workstations", "Alle Arbeitsplätze", "Geräteklasse Workstation", All(Is("class", "Workstation"))),
        new("laptops", "Alle Laptops", "Geräte, die sich als tragbar melden", All(Is("laptop", "true"))),
        new("macs", "Alle Macs", "Geräteklasse Mac", All(Is("class", "Mac"))),
        new("vms", "Alle virtuellen Maschinen", "Hyper-V, Proxmox, VMware und andere", All(Is("vm", "true"))),
        new("dcs", "Alle Domänencontroller", "Server mit der Rolle AD-Domain-Services", All(Is("role", "AD-Domain-Services"))),
        new("hyperv", "Alle Hyper-V-Hosts", "Server mit der Rolle Hyper-V", All(Is("role", "Hyper-V"))),
        new("unassigned", "Geräte ohne Kunden", "Neue Geräte, die noch niemand zugeordnet hat", All(new FilterNode { Field = "customer", Cmp = "empty" })),
    ];
}
