using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices.Vmware;

/// <summary>Verweis auf ein Objekt in vSphere, etwa eine VM: Art und Kennung.</summary>
public readonly record struct VimRef(string Type, string Id)
{
    public override string ToString() => $"{Type}:{Id}";
    public static VimRef? Of(XElement? e) => e is { Value.Length: > 0 } ? new((string?)e.Attribute("type") ?? "", e.Value) : null;
    public static VimRef? Parse(string? text) => text?.Split(':', 2) is [{ Length: > 0 } type, { Length: > 0 } id] ? new(type, id) : null;
}

/// <summary>Antwort auf einen Aufruf.</summary>
/// <param name="Fault">Art des Fehlers, etwa „InvalidLogin“. null = es ging.</param>
/// <param name="Problem">Der Fehler in einfachen Worten.</param>
public sealed record VimReply(XElement? Body, string? Fault = null, string? Problem = null)
{
    public bool Ok => Fault is null;
    /// <summary>Alle Rückgabewerte.</summary>
    public IEnumerable<XElement> Values => Body?.Kids("returnval") ?? [];
}

/// <summary>Ein gelesenes Objekt mit den Eigenschaften, die der Benutzer sehen darf.</summary>
public sealed class VimObject(VimRef self, IReadOnlyDictionary<string, XElement> values)
{
    public VimRef Ref => self;
    public string Id => self.Id;
    public XElement? this[string path] => values.GetValueOrDefault(path);
    public string? Text(string path) => values.GetValueOrDefault(path)?.Value is { Length: > 0 } text ? text : null;
    public long? Number(string path) => Vim.Number(values.GetValueOrDefault(path));
    public bool? Yes(string path) => Vim.Yes(values.GetValueOrDefault(path));
    public VimRef? Link(string path) => VimRef.Of(values.GetValueOrDefault(path));
    /// <summary>Elemente einer Liste. vSphere benennt sie nach ihrer Art, darum zählt nur die Reihenfolge.</summary>
    public IEnumerable<XElement> List(string path) => values.GetValueOrDefault(path)?.Elements() ?? [];
}

/// <summary>
/// Die Sprache von ESXi und vCenter (vSphere Web Services, SOAP): Aufrufe bauen und Antworten lesen. Jeder Text darin geht durch <see cref="Escape"/>.
/// </summary>
public static class Vim
{
    /// <summary>Damit antworten alle Versionen ab 6.0 gleich. Neue Aufrufe brauchen eine neuere Angabe.</summary>
    public const string Action = "urn:vim25/6.0", Action7 = "urn:vim25/7.0";
    private const string Head = """<?xml version="1.0" encoding="UTF-8"?><soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><soapenv:Body>""", Tail = "</soapenv:Body></soapenv:Envelope>";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    public static string Escape(string? text) => new XText(new string([.. (text ?? "").Where(XmlConvert.IsXmlChar)])).ToString();
    public static string Tag(string name, string? value) => value is null ? "" : $"<{name}>{Escape(value)}</{name}>";
    public static string Tag(string name, bool value) => $"<{name}>{(value ? "true" : "false")}</{name}>";
    public static string Tag(string name, VimRef value) => $"<{name} type=\"{Escape(value.Type).Replace("\"", "&quot;")}\">{Escape(value.Id)}</{name}>";
    public static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Ruft eine Methode an einem Objekt auf.</summary>
    public static RestCall Call(string method, VimRef target, string body = "", int seconds = 30, int bytes = RestCalls.DefaultBytes, bool must = false, bool mayDrop = false)
        => new("POST", RestCalls.SoapPath, $"{Head}<{method} xmlns=\"urn:vim25\">{Tag("_this", target)}{body}</{method}>{Tail}", seconds, bytes, mayDrop, must);

    // ---- Lesen ----
    public static string Props(string type, params string[] paths) => $"<propSet><type>{type}</type><all>false</all>{string.Concat(paths.Select(p => $"<pathSet>{p}</pathSet>"))}</propSet>";

    /// <summary>Alles unter einem Ordner: Rechenzentren, Cluster, Hosts, VMs, Datenspeicher und Netzwerke.</summary>
    private static readonly string Walk = Step("folder", "Folder", "childEntity", "folder", "hosts", "vms", "stores", "networks", "compute", "vapp", "pool") + Step("hosts", "Datacenter", "hostFolder", "folder") + Step("vms", "Datacenter", "vmFolder", "folder")
        + Step("stores", "Datacenter", "datastoreFolder", "folder") + Step("networks", "Datacenter", "networkFolder", "folder") + Step("compute", "ComputeResource", "host") + Step("vapp", "VirtualApp", "vm") + Step("pool", "VirtualApp", "resourcePool", "vapp", "pool");
    private static string Step(string name, string type, string path, params string[] next)
        => $"<selectSet xsi:type=\"TraversalSpec\"><name>{name}</name><type>{type}</type><path>{path}</path><skip>false</skip>{string.Concat(next.Select(n => $"<selectSet><name>{n}</name></selectSet>"))}</selectSet>";

    /// <summary>Liest Eigenschaften aller Objekte einer Art unterhalb des obersten Ordners.</summary>
    public static RestCall Tree(VimAbout about, string props, int seconds = 60) => Call("RetrieveProperties", about.Collector, $"<specSet>{props}<objectSet>{Tag("obj", about.Root)}<skip>false</skip>{Walk}</objectSet></specSet>", seconds, RestCalls.SoapMaxBytes);

    /// <summary>Liest Eigenschaften bestimmter Objekte.</summary>
    public static RestCall Get(VimAbout about, string props, IEnumerable<VimRef> objects, int seconds = 60)
        => Call("RetrieveProperties", about.Collector, $"<specSet>{props}{string.Concat(objects.Select(o => $"<objectSet>{Tag("obj", o)}<skip>false</skip></objectSet>"))}</specSet>", seconds, RestCalls.SoapMaxBytes);

    /// <summary>Liest Eigenschaften der Objekte, auf die eine Liste zeigt.</summary>
    public static RestCall Via(VimAbout about, string props, VimRef from, string path)
        => Call("RetrieveProperties", about.Collector, $"<specSet>{props}<objectSet>{Tag("obj", from)}<skip>true</skip><selectSet xsi:type=\"TraversalSpec\"><type>{from.Type}</type><path>{path}</path><skip>false</skip></selectSet></objectSet></specSet>", 30, RestCalls.SoapMaxBytes);

    public static VimReply Parse(RestResult? result)
    {
        if (result is null) return new(null, "Missing", "Das Gerät hat darauf nicht geantwortet.");
        if (result.Error is { } error) return new(null, "Failed", error);
        if (result.Truncated) return new(null, "Truncated", "Die Antwort war zu groß.");
        if (Read(result.Body) is not { } body) return new(null, "Unreadable", result.Status is 404 or 503 ? "Dort antwortet kein ESXi und kein vCenter. Stimmt der Port?" : "Die Antwort war nicht lesbar.");
        if (body.Name.LocalName != "Fault") return new(body);
        var detail = body.Descendants().FirstOrDefault(e => e.Name.LocalName == "detail")?.Elements().FirstOrDefault();
        var kind = detail is null ? "" : ((string?)detail.Attribute(Xsi + "type"))?.Split(':')[^1] ?? detail.Name.LocalName;
        if (kind.EndsWith("Fault", StringComparison.Ordinal)) kind = kind[..^5];
        return new(null, kind.Length > 0 ? kind : "Fault", Explain(kind, body.Kid("faultstring")?.Value, detail));
    }

    /// <summary>Der Inhalt des Umschlags. Verweise nach außen und eigene Zeichenfolgen sind verboten.</summary>
    private static XElement? Read(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false, IgnoreWhitespace = true });
            return XElement.Load(reader).Kid("Body")?.Elements().FirstOrDefault();
        }
        catch (XmlException) { return null; }
    }

    private static string Explain(string kind, string? message, XElement? detail) => kind switch
    {
        "InvalidLogin" => "Benutzer oder Kennwort stimmt nicht.",
        "NoPermission" => $"Der Benutzer, mit dem sich Bastion anmeldet, darf das nicht.{(detail?.Kid("privilegeId")?.Value is { Length: > 0 } right ? $" Ihm fehlt das Recht „{right}“." : "")}",
        "RestrictedVersion" or "LicenseRestricted" => "Die Lizenz dieses Hosts lässt das über die Schnittstelle nicht zu. Beim kostenlosen ESXi geht nur Ansehen.",
        "NotEnoughLicenses" or "NoLicenseServerConfigured" or "InvalidLicense" => "Dafür reicht die Lizenz nicht.",
        "HostAccessRestrictedToManagementServer" => "Der Host ist gesperrt (Lockdown) und nimmt Änderungen nur vom vCenter an.",
        "InvalidPowerState" => "Das passt nicht zum jetzigen Stand der VM. Frag den Stand neu ab.",
        "ToolsUnavailable" => "Die VMware Tools laufen in der VM nicht.",
        "TaskInProgress" => "Dort läuft gerade schon etwas anderes. Versuch es gleich noch einmal.",
        "ManagedObjectNotFound" or "NotFound" => "Das gibt es nicht mehr. Frag den Stand neu ab.",
        "NotAuthenticated" => "Die Anmeldung galt nicht mehr.",
        "InsufficientResourcesFault" or "InsufficientResources" => "Dem Host fehlen dafür Prozessorleistung oder Arbeitsspeicher.",
        "NoDiskSpace" => "Auf dem Datenspeicher ist kein Platz mehr.",
        "FileLocked" => "Eine Datei der VM ist gesperrt. Läuft gerade eine Datensicherung?",
        "RequestCanceled" => "Der Auftrag wurde abgebrochen.",
        "Timedout" => "Das hat zu lange gedauert.",
        "InvalidState" => "Das geht im jetzigen Zustand nicht.",
        _ when message?.Contains("Unsupported version", StringComparison.OrdinalIgnoreCase) == true => "Diese Version von VMware ist zu alt. Bastion braucht mindestens ESXi oder vCenter 6.0.",
        _ => Clean(message) is { Length: > 0 } text ? text : "VMware nannte keinen Grund.",
    };

    /// <summary>Fehler eines Auftrags, der im Hintergrund lief (LocalizedMethodFault).</summary>
    public static string Explain(XElement? error)
    {
        var fault = error?.Kid("fault");
        var kind = ((string?)fault?.Attribute(Xsi + "type"))?.Split(':')[^1] ?? "";
        return Explain(kind, error?.Kid("localizedMessage")?.Value, fault);
    }

    public static string Clean(string? text)
    {
        var clean = (CleanText.Of(text) ?? "").ReplaceLineEndings(" ").Trim();
        return clean.Length > 500 ? clean[..500] + " …" : clean;
    }

    public static List<VimObject> Objects(VimReply reply) => [.. reply.Values.Select(v => v.Kid("obj") is { } obj && VimRef.Of(obj) is { } self
        ? new VimObject(self, v.Kids("propSet").Where(p => p.Kid("name") is not null && p.Kid("val") is not null).GroupBy(p => p.Kid("name")!.Value).ToDictionary(g => g.Key, g => g.First().Kid("val")!)) : null).OfType<VimObject>()];

    // ---- Werte ----
    public static XElement? Kid(this XElement? e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
    /// <summary>Wert ein paar Ebenen tiefer, durch Punkte getrennt.</summary>
    public static XElement? At(this XElement? e, string path) => path.Split('.').Aggregate(e, (x, name) => x.Kid(name));
    public static IEnumerable<XElement> Kids(this XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name);
    public static string? Text(this XElement? e, string path) => e.At(path)?.Value is { Length: > 0 } text ? Clean(text) : null;
    public static string Kind(this XElement? e) => ((string?)e?.Attribute(Xsi + "type"))?.Split(':')[^1] ?? "";
    public static long? Number(XElement? e) => long.TryParse(e?.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;
    public static long? Number(this XElement? e, string path) => Number(e.At(path));
    public static bool? Yes(XElement? e) => e?.Value switch { "true" or "1" => true, "false" or "0" => false, _ => null };
    public static bool? Yes(this XElement? e, string path) => Yes(e.At(path));
    public static long? Time(XElement? e) => DateTimeOffset.TryParse(e?.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year > 1970 ? at.ToUnixTimeMilliseconds() : null;
    public static long? Time(this XElement? e, string path) => Time(e.At(path));
}

/// <summary>Womit Bastion spricht. Sagt das Gerät schon vor der Anmeldung.</summary>
public sealed record VimAbout(string Product, string Version, string Build, string Api, bool VCenter, string Uuid, VimRef Root, VimRef Collector, VimRef Session, VimRef? Alarms, VimRef? Events, VimRef? Licenses, VimRef? Rights, VimRef? Tasks)
{
    public static readonly RestCall Question = Vim.Call("RetrieveServiceContent", new("ServiceInstance", "ServiceInstance"), must: true);

    public static VimAbout? Read(VimReply reply)
    {
        if (reply.Values.FirstOrDefault() is not { } c || c.Kid("about") is not { } a || VimRef.Of(c.Kid("rootFolder")) is not { } root || VimRef.Of(c.Kid("propertyCollector")) is not { } collector || VimRef.Of(c.Kid("sessionManager")) is not { } session) return null;
        return new(a.Text("name") ?? "VMware", a.Text("version") ?? "", a.Text("build") ?? "", a.Text("apiVersion") ?? "", a.Text("apiType") == "VirtualCenter", a.Text("instanceUuid") ?? "", root, collector, session,
            VimRef.Of(c.Kid("alarmManager")), VimRef.Of(c.Kid("eventManager")), VimRef.Of(c.Kid("licenseManager")), VimRef.Of(c.Kid("authorizationManager")), VimRef.Of(c.Kid("taskManager")));
    }

    public int Major => int.TryParse(Api.Split('.')[0], out var n) ? n : 0;
    /// <summary>Einen einzelnen Alarm zurücksetzen geht seit vSphere 7.</summary>
    public bool CanReset => VCenter && Major >= 7;
}
