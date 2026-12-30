using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>Findet zu einem Gerät aus Entra oder Intune das Gerät in Bastion, immer nur beim selben Kunden: über die Kennung in Entra, die Seriennummer und zuletzt den Namen.</summary>
public sealed class M365Match
{
    public sealed record Agent(Guid Id, string Name, string Computer, string? Serial, string? Entra);
    private readonly Dictionary<string, Agent> _entra = new(StringComparer.OrdinalIgnoreCase), _serial = new(StringComparer.OrdinalIgnoreCase), _name = new(StringComparer.OrdinalIgnoreCase);

    public M365Match(IEnumerable<Agent> agents)
    {
        foreach (var a in agents)
        {
            if (a.Entra is { Length: > 0 } id) _entra.TryAdd(id, a);
            if (Agents.DeviceReturn.Serial(a.Serial) is { } serial) _serial.TryAdd(serial, a);
            // Kurzer Name: Ein Agent meldet manchmal „pc1.example.com“, Entra immer „pc1“.
            _name.TryAdd(Short(a.Computer), a);
        }
    }

    private static string Short(string name) => name.Split('.')[0].Trim();

    public Agent? Find(M365Device d) => !d.Pc ? null : _entra.GetValueOrDefault(d.Id) ?? (Agents.DeviceReturn.Serial(d.Serial) is { } serial ? _serial.GetValueOrDefault(serial) : null) ?? (d.Name.Length > 0 ? _name.GetValueOrDefault(Short(d.Name)) : null);

    public static async Task<M365Match> LoadAsync(BastionDbContext db, Guid tenant, CancellationToken ct)
    {
        var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && db.M365Tenants.Any(t => t.Id == tenant && t.CustomerId == a.Site!.CustomerId)).Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.SerialNumber }).ToListAsync(ct);
        var ids = agents.Select(a => a.Id).ToList();
        var joined = (await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == "sys.entra" && ids.Contains(s.AgentId)).Select(s => new { s.AgentId, s.DataJson }).ToListAsync(ct)).ToDictionary(s => s.AgentId, s => Ident(s.DataJson));
        return new(agents.Select(a => new Agent(a.Id, a.Hostname, a.SystemHostname ?? a.Hostname, a.SerialNumber, joined.GetValueOrDefault(a.Id))));
    }

    /// <summary>Kennung in Entra ID aus dem Inventar des Geräts.</summary>
    internal static string? Ident(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Find(doc.RootElement);
        }
        catch (JsonException) { return null; }

        static string? Find(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object when e.TryGetProperty("ident", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out _) => id.GetString(),
            JsonValueKind.Object => e.EnumerateObject().Select(p => Find(p.Value)).FirstOrDefault(x => x is not null),
            JsonValueKind.Array => e.EnumerateArray().Select(Find).FirstOrDefault(x => x is not null),
            _ => null,
        };
    }
}
