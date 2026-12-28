using Bastion.Shared.Contracts;

namespace Bastion.Agent.Roles;

/// <summary>IIS: Seiten und Anwendungspools liest web.ps1, die Protokolle <see cref="WebLogs"/>. Andere Webserver unter Windows stehen nur mit Version und Zustand da.</summary>
internal sealed class WebRoleService(ServerService service) : PowerShellService(service, () => false)
{
    private static readonly string[] Others = ["httpd.exe", "nginx.exe", "caddy.exe"];

    public override bool Here() => OperatingSystem.IsWindows() && (Iis || ServicePrograms.Find(Others).Count > 0);

    private static bool Iis => OperatingSystem.IsWindows() && Platform.WindowsServices.Installed("W3SVC");

    public override async Task<ServiceStateDto> ReadAsync() => Extend(Iis ? await base.ReadAsync() : new([], new() { ["instances"] = [], ["sites"] = [], ["pools"] = [], ["errors"] = [] }));

    public override async Task<RoleResult> RunAsync(RoleOrder order)
    {
        if (order.Op.Key == "error.lines") return await LinesAsync(order.Ids[0]);
        if (order.Ids.FirstOrDefault(i => !i.StartsWith("iis", StringComparison.Ordinal)) is not null) throw new InvalidOperationException("Das geht hier nur beim IIS.");
        var result = await base.RunAsync(order);
        return result.State is { } state ? result with { State = Extend(state) } : result;
    }

    private List<Dictionary<string, object?>>? _sites;

    private ServiceStateDto Extend(ServiceStateDto state)
    {
        if (state.Tables.GetValueOrDefault("sites") is { } sites && Iis)
        {
            _sites = sites;
            Count(state, sites, WebLogs.Read(Folders(sites), DateTimeOffset.UtcNow));
        }
        if (OperatingSystem.IsWindows()) foreach (var p in ServicePrograms.Find(Others)) state.Tables["instances"].Add(Other(p, ServicePrograms.Runs(p.Name)));
        return state;
    }

    internal static Dictionary<string, object?> Other(ServiceProgram p, bool run)
    {
        var name = Path.GetFileName(p.Program.Replace('\\', '/')).ToLowerInvariant() switch { "httpd.exe" => "Apache", "nginx.exe" => "nginx", _ => "Caddy" };
        return new()
        {
            ["id"] = p.Name, ["title"] = name, ["product"] = $"{name} {p.Version}".Trim(), ["state"] = run ? "Läuft" : "Gestoppt", ["tone"] = run ? "ok" : "bad", ["run"] = run ? 1L : 0L, ["type"] = "other", ["check"] = 0L, ["reload"] = 0L, ["restart"] = 0L,
            ["source"] = $"Windows-Dienst {p.Name}", ["note"] = "Seiten und Fehler zeigt Bastion unter Windows nur beim IIS.",
        };
    }

    /// <summary>Trägt die Fehler bei Seiten und Webserver ein.</summary>
    internal static void Count(ServiceStateDto state, List<Dictionary<string, object?>> sites, IReadOnlyList<WebHit> hits)
    {
        state.Tables["errors"] = WebLogs.Rows(hits, Names(sites));
        foreach (var s in sites) if (s.ContainsKey("log")) s["errors"] = (long)hits.Count(h => h.Code >= 500 && h.Site == Number(s));
        foreach (var i in state.Tables.GetValueOrDefault("instances") ?? []) i["errors"] = (long)hits.Count(h => h.Code >= 500);
    }

    private static string Number(Dictionary<string, object?> site) => ((string)site["id"]!).Split('|')[^1];
    private static Dictionary<string, string> Names(List<Dictionary<string, object?>> sites) => sites.ToDictionary(Number, s => s.GetValueOrDefault("title") as string ?? "");
    private static IEnumerable<(string, string)> Folders(List<Dictionary<string, object?>> sites) => sites.Where(s => s.GetValueOrDefault("log") is string).Select(s => (Number(s), (string)s["log"]!));

    private async Task<RoleResult> LinesAsync(string id)
    {
        // Die Seiten kennt der Agent meist noch vom letzten Lesen.
        var sites = _sites ?? (await ReadAsync()).Tables.GetValueOrDefault("sites") ?? [];
        var hits = WebLogs.Read(Folders(sites), DateTimeOffset.UtcNow);
        var rows = LinesOf(id, hits, Names(sites));
        return new(rows.Count == 1 ? "Ein Eintrag aus den letzten 24 Stunden." : $"{rows.Count} Einträge aus den letzten 24 Stunden.", Rows: rows);
    }

    internal static List<Dictionary<string, object?>> LinesOf(string id, IReadOnlyList<WebHit> hits, IReadOnlyDictionary<string, string> names)
        => id.Split('|', 4) is not [_, var site, var code, var path] ? []
            : [.. hits.Where(h => h.Path == path && h.Shown == code && (names.GetValueOrDefault(h.Site) ?? "") == site).OrderByDescending(h => h.At).Take(100)
                .Select(h => new Dictionary<string, object?> { ["title"] = h.At.ToUnixTimeMilliseconds(), ["method"] = h.Method, ["address"] = h.Path, ["code"] = h.Shown })];
}
