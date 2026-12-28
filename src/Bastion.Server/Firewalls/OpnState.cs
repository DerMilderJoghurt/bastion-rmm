using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Firewalls;

/// <summary>Was die Firewall über ein Feld sagt.</summary>
/// <param name="Many">Mehrere Werte, mit Komma getrennt.</param>
/// <param name="Options">Paare aus Wert und Text.</param>
public sealed record OpnField(string Type = "", string? Default = null, bool Required = false, bool Many = false, IReadOnlyList<string[]>? Options = null);

/// <summary>Ein gelesener Bereich. Jeder Eintrag hat „.id“, dazu unter „%Feld“ den Text zum Wert, wenn er anders lautet.</summary>
/// <param name="Missing">Diese Version kennt den Bereich nicht.</param>
public sealed record OpnPart(IReadOnlyList<Dictionary<string, string>>? Rows = null, IReadOnlyDictionary<string, OpnField>? Fields = null, bool Single = false, bool Missing = false, string? Error = null);

/// <summary>Gespeicherter Stand einer Firewall.</summary>
/// <param name="Live">Antworten auf <see cref="OpnCatalog.Lives"/>, wie sie die Firewall gibt.</param>
public sealed record OpnState(Dictionary<string, OpnPart> Areas, Dictionary<string, JsonElement> Live)
{
    /// <summary>Quellen, die nach dem letzten ganzen Lesen einzeln abgefragt wurden, und wann (ab 0.106.0). Alles Übrige ist so alt wie der ganze Stand.</summary>
    public Dictionary<string, DateTimeOffset>? Times { get; init; }


    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static OpnState? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) || JsonSerializer.Deserialize<OpnState>(json, Json) is not { Areas: not null } state ? null : state with { Live = state.Live ?? [] }; }
        catch (JsonException) { return null; }
    }

    public string Write() => JsonSerializer.Serialize(this, Json);

    public static async Task<OpnState?> LoadAsync(BastionDbContext db, Guid agent, CancellationToken ct)
        => Parse(await db.Firewalls.AsNoTracking().Where(f => f.AgentId == agent).Select(f => f.DataJson).FirstOrDefaultAsync(ct));

    public OpnPart? Part(string source) => Areas.GetValueOrDefault(source);

    /// <summary>Einträge eines Bereichs in der Reihenfolge, in der sie gelten.</summary>
    public IReadOnlyList<Dictionary<string, string>> Rows(OpnArea area)
    {
        IEnumerable<Dictionary<string, string>> rows = Part(area.Source)?.Rows ?? [];
        if (area.Only is { } only) rows = rows.Where(r => r.GetValueOrDefault(only.Field) == only.Value);
        return area.Order is { } order ? [.. rows.OrderBy(r => r.GetValueOrDefault("prio_group"), StringComparer.Ordinal).ThenBy(r => Number(r.GetValueOrDefault(order)))] : [.. rows];
    }

    public Dictionary<string, string> One(string source) => Part(source)?.Rows is [var row, ..] ? row : [];

    /// <summary>Namen der Geräte zu ihrer Adresse: was jemand eingetragen hat, sonst was das Gerät beim DHCP angibt.</summary>
    public Dictionary<string, string?> Names()
    {
        var names = new Dictionary<string, string?>();
        void Add(string? address, params string?[] texts)
        {
            if (texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t) && t != "*") is not { } name) return;
            foreach (var one in (address ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) names[one] = name;
        }
        foreach (var lease in OpnCatalog.Lives.Where(l => l.Key.StartsWith("leases", StringComparison.Ordinal)).SelectMany(l => LiveRows(l.Key))) Add(lease.GetValueOrDefault("address"), lease.GetValueOrDefault("hostname"));
        foreach (var r in Part("dns-hosts")?.Rows ?? []) Add(r.GetValueOrDefault("server"), r.GetValueOrDefault("description"), r.GetValueOrDefault("hostname"));
        foreach (var r in Part("dnsmasq-hosts")?.Rows ?? []) Add(r.GetValueOrDefault("ip"), r.GetValueOrDefault("descr"), r.GetValueOrDefault("host"));
        foreach (var r in Part("kea-reservations")?.Rows ?? []) Add(r.GetValueOrDefault("ip_address"), r.GetValueOrDefault("description"), r.GetValueOrDefault("hostname"));
        return names;
    }

    /// <summary>Zeilen einer Antwort mit „rows“, alle Werte als Text.</summary>
    public List<Dictionary<string, string>> LiveRows(string key)
    {
        if (!Live.TryGetValue(key, out var data) || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return [];
        return [.. rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).Select(r => r.EnumerateObject().Where(v => v.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object or JsonValueKind.Array)).ToDictionary(v => v.Name, v => v.Value.ToString()))];
    }

    internal static long Number(string? text) => long.TryParse(text, out var n) ? n : 0;
}
