using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bastion.Shared.Contracts;

/// <summary>Firewall eines Geräts (ab Agent 0.66.0).</summary>
/// <param name="Kind">windows, ufw, firewalld oder mac. Danach richtet sich, was sich einstellen lässt.</param>
/// <param name="Profiles">Was sich einzeln ein- und ausschalten lässt: unter Windows die drei Profile, sonst ein Eintrag „all“.</param>
/// <param name="Scopes">Wofür eine Regel gelten kann: Profile (Windows) oder Zonen (firewalld).</param>
/// <param name="More">Regeln, die wegen der Menge fehlen.</param>
/// <param name="Note">Hinweis für den Techniker, zum Beispiel dass der Firewalldienst nicht läuft.</param>
public sealed record FirewallDto(string Kind, IReadOnlyList<FirewallProfileDto> Profiles, IReadOnlyList<FirewallRuleDto> Rules,
    IReadOnlyList<string>? Scopes = null, int More = 0, string? Note = null)
{
    private const int MaxJsonBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Windows hat leicht 600 Regeln. Ungepackt wären sie zu groß für eine Nachricht.</summary>
    public string Pack()
    {
        using var buffer = new MemoryStream();
        using (var packed = new BrotliStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) JsonSerializer.Serialize(packed, this, Json);
        return Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>null, wenn der Text nicht lesbar oder ausgepackt zu groß ist.</summary>
    public static FirewallDto? Unpack(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            using var packed = new BrotliStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
            using var json = new MemoryStream();
            var part = new byte[64 * 1024];
            for (int n; (n = packed.Read(part)) > 0;)
            {
                if (json.Length + n > MaxJsonBytes) return null;
                json.Write(part, 0, n);
            }
            return Valid(JsonSerializer.Deserialize<FirewallDto>(json.GetBuffer().AsSpan(0, (int)json.Length), Json));
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidOperationException or JsonException or IOException) { return null; }
    }

    public static FirewallDto? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : Valid(JsonSerializer.Deserialize<FirewallDto>(json, Json)); }
        catch (JsonException) { return null; }
    }

    private static FirewallDto? Valid(FirewallDto? f) => f is { Kind: not null, Profiles: not null, Rules: not null }
        && f.Profiles.All(p => p is { Key: not null }) && f.Rules.All(r => r is { Id: not null, Name: not null }) ? f : null;
}

/// <param name="Key">domain, private, public oder all.</param>
/// <param name="Inbound">Was ohne passende Regel gilt: block, allow oder all (sperrt auch Erlaubtes). null = unbekannt.</param>
/// <param name="Active">Das Profil gilt gerade für mindestens eine Netzwerkverbindung.</param>
/// <param name="Policy">gpo oder mdm, wenn eine Richtlinie den Schalter vorgibt.</param>
/// <param name="OnlyPolicyRules">Eine Richtlinie lässt nur ihre eigenen Regeln gelten, lokale wirken nicht.</param>
public sealed record FirewallProfileDto(string Key, bool Enabled, string? Inbound = null, string? Outbound = null, bool Active = false,
    string? Policy = null, bool OnlyPolicyRules = false);

/// <param name="Id">Kennung am Gerät. Nur Regeln aus dem aktuellen Stand lassen sich damit ändern.</param>
/// <param name="Scopes">Profile oder Zonen, null = alle.</param>
/// <param name="Protocol">TCP, UDP, ICMPv4 …, null = jedes.</param>
/// <param name="Policy">gpo oder mdm, wenn die Regel aus einer Richtlinie kommt.</param>
/// <param name="Builtin">Gehört zu Windows oder einem Programm. Name, Programm, Protokoll und Port stehen fest.</param>
/// <param name="Locked">Lässt sich hier nicht ändern.</param>
/// <param name="Extra">Weitere Bedingungen der Regel, die Bastion nur anzeigt.</param>
public sealed record FirewallRuleDto(string Id, string Name, bool In, bool Allow, bool Enabled, IReadOnlyList<string>? Scopes = null,
    string? Protocol = null, string? LocalPort = null, string? RemotePort = null, string? Remote = null, string? Program = null,
    string? Policy = null, bool Builtin = false, bool Locked = false, string? Extra = null, string? Description = null);
