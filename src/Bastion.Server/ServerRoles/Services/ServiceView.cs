using System.Net;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Stand eines Dienstes für die Seite und die API: mit Hinweisen, Zahlen und den Geräten aus Bastion, die in den Zeilen vorkommen.</summary>
public sealed class ServiceView(KnownDevices known, ServiceChains chains, TimeProvider time)
{
    /// <summary>So heißt neben der Spalte „device“ die Adresse der Geräteseite.</summary>
    public const string Url = "deviceUrl";

    public async Task<JsonObject> BuildAsync(BastionDbContext db, AgentEntity agent, ServerService service, ServiceStateDto state, DateTimeOffset at, bool live, CancellationToken ct)
    {
        if (chains.Rows(agent.Id, service.Key).ToList() is { Count: > 0 } runs) state.Tables[ServerServices.RunTable.Key] = [.. runs.Concat(state.Tables.GetValueOrDefault(ServerServices.RunTable.Key) ?? []).OrderByDescending(r => InsightBuilder.Number(r, "start"))];
        if (service.Key == ServerServices.Replica.Key) await TestsAsync(db, agent, state, ct);
        return await BuildAsync(db, service, state, at, live, agent.Site?.CustomerId, agent.SiteId, ct);
    }

    /// <summary>Dasselbe für alles, was keinen Agent hat.</summary>
    public async Task<JsonObject> BuildAsync(BastionDbContext db, ServerService service, ServiceStateDto state, DateTimeOffset at, bool live, Guid? customer, Guid? site, CancellationToken ct)
    {
        var insight = ServiceInsights.Of(service, state, time.GetUtcNow());
        KnownDevices.List? devices = null;
        foreach (var (name, rows) in state.Tables)
        {
            if (service.Table(name) is not { } table) continue;
            if (table.Columns.Any(c => c.Type == "device")) devices ??= await known.ForAsync(db, customer, ct);
            Fill(table, rows, devices, site);
        }
        return new JsonObject
        {
            ["at"] = at.ToString("O"), ["live"] = live, ["facts"] = ServiceStore.ToNode(state.Facts), ["tables"] = ServiceStore.ToNode(state.Tables), ["cut"] = state.Cut is null ? null : ServiceStore.ToNode(state.Cut),
            ["errors"] = state.Errors is null ? null : ServiceStore.ToNode(state.Errors.ToDictionary(e => e.Key, e => Texts.Say(e.Value))),
            ["hints"] = new JsonArray([.. insight.Hints.Select(h => new JsonObject { ["tone"] = h.Tone, ["title"] = Texts.Say(h.Title), ["text"] = Texts.Say(h.Text), ["table"] = h.Table, ["id"] = h.Id, ["op"] = h.Op, ["instance"] = h.Instance })]),
            ["tiles"] = new JsonArray([.. insight.Tiles.Select(t => new JsonObject { ["title"] = Texts.Say(t.Title), ["value"] = Texts.Say(t.Value), ["text"] = Texts.Say(t.Text), ["tone"] = t.Tone, ["table"] = t.Table, ["instance"] = t.Instance })]),
            ["cards"] = new JsonArray([.. insight.Cards.Select(c => new JsonObject
            {
                ["title"] = Texts.Say(c.Title), ["op"] = c.Op, ["values"] = c.Values is null ? null : ServiceStore.ToNode(c.Values), ["instance"] = c.Instance,
                ["facts"] = new JsonArray([.. c.Facts.Select(f => new JsonObject { ["title"] = Texts.Say(f.Title), ["value"] = f.Type == "mono" ? f.Value : Texts.Say(f.Value), ["type"] = f.Type, ["tone"] = f.Tone })]),
            })]),
        };
    }

    /// <summary>Ein Testfailover läuft auf dem Server mit der Kopie, nur er kennt den Zeitpunkt. Der andere zeigt ihn hier mit an.</summary>
    private async Task TestsAsync(BastionDbContext db, AgentEntity agent, ServiceStateDto state, CancellationToken ct)
    {
        foreach (var partner in (state.Tables.GetValueOrDefault("vms") ?? []).Where(r => InsightBuilder.Text(r, "side") == "primary").GroupBy(r => InsightBuilder.Text(r, "partner"), StringComparer.OrdinalIgnoreCase))
        {
            if (partner.Key.Length == 0 || (await known.ForAsync(db, agent.Site?.CustomerId, ct)).ByName(partner.Key, agent.SiteId) is not { Id: { } id }) continue;
            var far = ServiceStore.Read(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == ServerServices.Replica.Kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct))?.Tables.GetValueOrDefault("vms") ?? [];
            foreach (var row in partner)
                if (far.FirstOrDefault(f => InsightBuilder.Text(f, "title").Equals(InsightBuilder.Text(row, "title"), StringComparison.OrdinalIgnoreCase)) is { } copy)
                {
                    if (InsightBuilder.Number(copy, "test") is { } at && at > (InsightBuilder.Number(row, "test") ?? 0)) row["test"] = copy["test"];
                    row["testing"] = copy.GetValueOrDefault("testing");
                }
        }
    }

    /// <summary>Trägt Gerät und Hersteller ein. Die Zuordnung ändert sich mit Bastion und nicht mit dem Server, deshalb steht sie nicht im gespeicherten Stand.</summary>
    internal static void Fill(ServiceTable table, List<Dictionary<string, object?>> rows, KnownDevices.List? devices, Guid? site)
    {
        var (device, vendor) = (table.Columns.Any(c => c.Type == "device"), table.Columns.Any(c => c.Key == "vendor"));
        if (!device && !vendor) return;
        foreach (var row in rows)
        {
            if (vendor && MacVendors.Find(row.GetValueOrDefault("mac") as string) is { } maker) row["vendor"] = maker;
            if (!device || devices is null || Find(row, devices, site) is not { Url: { } url } found) continue;
            (row["device"], row[Url]) = (found.Name, url);
        }
    }

    private static KnownDevice? Find(Dictionary<string, object?> row, KnownDevices.List devices, Guid? site)
    {
        string? Of(string key) => row.GetValueOrDefault(key) as string is { Length: > 0 } text ? text.TrimStart('\\') : null;
        // Eine MAC-Adresse ist eindeutig. Kennt Bastion sie nicht, kann hinter der IP-Adresse längst ein anderes Gerät stecken.
        if (Of("mac") is { } mac) return mac.ToUpperInvariant().Replace('-', ':').Split('\n').Select(devices.ByMac).FirstOrDefault(d => d is { Url: not null });
        foreach (var text in new[] { Of("device"), Of("text"), Of("title") }.OfType<string>())
            if (IPAddress.TryParse(text, out var ip)) { if (devices.ByIp(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString(), site) is { Url: not null } at) return at; }
        return Of("device") is { } name && !IPAddress.TryParse(name, out _) ? devices.ByName(name, site) : null;
    }
}
