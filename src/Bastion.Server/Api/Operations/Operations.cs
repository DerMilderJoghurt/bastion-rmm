using System.Text.Json;

namespace Bastion.Server.Api;

/// <summary>
/// Verzeichnis aller Funktionen der API (ab 0.93.0). Jede neue Funktion der Oberfläche bekommt hier ihren Eintrag; ein Test meldet Handler, die weder hier
/// noch in <see cref="ApiLeftOut"/> stehen. Die Angaben einer Funktion liest <see cref="ApiParameters"/> aus dem Handler selbst.
/// </summary>
public static partial class Operations
{
    private static readonly Lazy<IReadOnlyList<Operation>> Built = new(() => [.. ForDevices(), .. ForDeviceTools(), .. ForServerServices(), .. ForDeviceChecks(), .. ForDirectory(), .. ForNetworkDevices(), .. ForCustomers(), .. ForMicrosoft365(), .. ForMonitoring(), .. ForPatching(), .. ForPackages(), .. ForOwnPackages(), .. ForPackageStorage(), .. ForJobs(), .. ForBaselines(), .. ForCredentials(), .. ForLibrary(), .. ForCommunity(), .. ForWorkflows(), .. ForCommands(), .. ForInventory(), .. ForSecurity(), .. ForDefender(), .. ForSoftware(), .. ForMessages(), .. ForUsers(), .. ForSettings(), .. ForAgents(), .. ForServer()]);
    public static IReadOnlyList<Operation> All => Built.Value;
    /// <summary>Was unter /api/v1 erreichbar ist.</summary>
    public static IEnumerable<Operation> Rest => All.Where(o => !o.Mcp);

    /// <summary>Ein Handler einer Seite. GET liest, alles andere drückt den Knopf.</summary>
    private static Operation Page(string method, string path, string id, string tag, string summary, string page, string handler = "") => new(method, path, id, tag, summary, new PageTarget(page, handler, method == "GET" ? "GET" : "POST"));
    /// <summary>Ein Handler, der JSON liefert, aber über POST geht, oder umgekehrt.</summary>
    private static Operation PageVia(string verb, string method, string path, string id, string tag, string summary, string page, string handler = "") => new(method, path, id, tag, summary, new PageTarget(page, handler, verb));
    /// <summary>Ein Weg, den es schon gibt.</summary>
    private static Operation Route(string method, string path, string id, string tag, string summary, string pattern) => new(method, path, id, tag, summary, new RouteTarget(pattern, method == "GET" ? "GET" : "POST"));
    /// <summary>Eine Abfrage nur für die API.</summary>
    private static Operation Query(string path, string id, string tag, string summary, Delegate run) => new("GET", path, id, tag, summary, new QueryTarget(run));
    /// <summary>Die Einstellungen einer Seite, so wie sie in ihren Formularen stehen.</summary>
    private static Operation Forms(string path, string id, string tag, string summary, string page) => new("GET", path, id, tag, summary, new FormsTarget(page));

    /// <summary>JSON aus der Datenbank als JSON weitergeben und nicht als Text.</summary>
    internal static JsonElement? Json(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { using var document = JsonDocument.Parse(text); return document.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }
}
