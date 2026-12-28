namespace Bastion.Server.Firewalls;

/// <summary>Stand einer Firewall, wie ihn die Seite braucht: Einträge, dazu zu jedem Feld Name, Art und Auswahl.</summary>
public static class OpnView
{
    /// <summary>Hier nennt die OPNsense zwar eine Auswahl, aber nur aus dem, was schon dasteht. Ausgefüllt wird frei.</summary>
    private static readonly HashSet<string> Free = ["AliasContent", "Network", "NetworkAlias", "NetworkMapped", "Hostname", "CSVList", "MacAddress", "IKEAddress", "RemoteHost", "IPPort", "Text", "DomainIP", "KeaPools", "KeaStaticRoutes", "KeaClasslessStaticRoute", "AliasReflector"];

    /// <returns>bool, secret, select, many, lines (je Zeile ein Eintrag), list (mit Komma), network, port oder text.</returns>
    public static string Kind(string name, OpnField field) => OpnPlans.IsSecret(name) ? "secret" : field.Type switch
    {
        "Boolean" => "bool",
        "AliasContent" or "KeaPools" or "KeaStaticRoutes" or "KeaClasslessStaticRoute" => "lines",
        "NetworkAlias" or "NetworkMapped" => "network",
        "Port" or "PortMapped" => "port",
        _ when Free.Contains(field.Type) => field.Many || field.Options is not null ? "list" : "text",
        _ => field.Options is null ? "text" : field.Many ? "many" : "select",
    };

    private static object Field(string area, string key, OpnField? f, bool front) => new
    {
        key, label = OpnCatalog.Label(area, key), hint = OpnCatalog.Hint(area, key), kind = f is null ? "text" : Kind(key, f), front, named = OpnCatalog.Named(key), required = f?.Required ?? false, start = f?.Default ?? "",
        options = f is not null && Kind(key, f) is "select" or "many" ? f?.Options : null,
    };

    /// <summary>Felder eines Bereichs: erst die wichtigen in unserer Reihenfolge, dann der Rest in der der Firewall.</summary>
    private static IEnumerable<object> Fields(OpnArea area, IReadOnlyDictionary<string, OpnField> fields)
    {
        bool Known(string key) => fields.ContainsKey(key) || area.Virtual?.Contains(key) == true;
        var front = area.Front.Where(Known).ToList();
        // Das Paket kennt nur eins von beiden, je nach Version.
        front = [.. front.Where(f => f != "disabled" || !fields.ContainsKey("enabled"))];
        return front.Select(f => Field(area.Key, f, fields.GetValueOrDefault(f), true)).Concat(fields.Where(f => !front.Contains(f.Key) && !OpnCatalog.IsInner(f.Key) && !(area.Virtual?.Contains("network") == true && f.Key is "subnet" or "subnet_bits") && area.Only?.Field != f.Key).Select(f => Field(area.Key, f.Key, f.Value, false)));
    }

    public static object Areas(OpnState state) => OpnCatalog.Areas.Where(a => state.Part(a.Source) is { Missing: false }).ToDictionary(a => a.Key, a =>
    {
        var part = state.Part(a.Source)!;
        return (object)new { rows = state.Rows(a), error = part.Error, columns = a.Columns, fields = part.Fields is { } f ? Fields(a, f).Concat(a.Columns.Where(c => !a.Front.Contains(c) && OpnCatalog.IsInner(c) && f.ContainsKey(c)).Select(c => Field(a.Key, c, f[c], false))) : [] };
    });

    public static object Forms(OpnState state) => OpnCatalog.Forms.Where(f => state.Part(f.Key) is { Missing: false, Fields: not null }).Select(f =>
    {
        var fields = state.Part(f.Key)!.Fields!;
        return new
        {
            key = f.Key, label = f.Label, right = OpnRights.OfForm(f.Key), values = state.One(f.Key),
            fields = f.Front.Where(fields.ContainsKey).Select(k => Field(f.Key, k, fields[k], true)).Concat(fields.Where(x => !f.Front.Contains(x.Key) && !OpnCatalog.IsInner(x.Key)).Select(x => Field(f.Key, x.Key, x.Value, false))),
        };
    });
}
