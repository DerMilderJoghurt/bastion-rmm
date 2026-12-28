using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Certificates;

/// <param name="Reason">Warum es ausgeblendet ist.</param>
public sealed record HiddenCertificate([property: AsIs] string Reason, [property: AsIs] string By, DateTimeOffset At);

/// <summary>Ein Zertifikat auf einem Gerät. Liegt es dort an mehreren Stellen, ist es trotzdem nur eine Zeile.</summary>
/// <param name="Id">Gerät und Fingerabdruck.</param>
/// <param name="Uses">Wer es benutzt. null = das Gerät weiß es nicht, leer = niemand.</param>
/// <param name="Old">Der Agent ist zu alt, um zu wissen, wer es benutzt.</param>
/// <param name="Tone">bad, warn, ok oder leer, wenn es niemanden stört.</param>
/// <param name="Life">So viel der Laufzeit ist vorbei, in Prozent.</param>
/// <param name="Delete">Der Benutzer kann es vom Gerät löschen. <paramref name="Locked"/> nennt sonst den Grund.</param>
/// <param name="At">Wann das Gerät es gemeldet hat.</param>
public sealed record CertificateRow(string Id, Guid Agent, [property: AsIs] string Device, [property: AsIs] string? Customer, Guid? CustomerId, [property: AsIs] string? Site, bool Server, bool Online, [property: AsIs] string Subject, [property: AsIs] string? Names, [property: AsIs] string Issuer, bool Self,
    DateTimeOffset From, DateTimeOffset To, string Thumbprint, IReadOnlyList<string> Stores, bool? HasKey, IReadOnlyList<string>? Uses, string? Renew, string? RenewNote, bool Ca, string? Key, int Days, string State, string Tone, int Life, HiddenCertificate? Hidden, bool Manage, bool Delete, string? Locked, bool Old, DateTimeOffset At)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool Trouble => Hidden is null && (Tone is "bad" or "warn");
}

/// <summary>Alle Zertifikate aller Geräte, so wie sie im Inventar stehen (ab 0.104.0).</summary>
public sealed class CertificateBoard(CertificateSettings settings, AgentConnectionTracker tracker, TimeProvider time)
{
    public static string IdOf(Guid agent, string thumbprint) => $"{agent:N}{thumbprint.ToUpperInvariant()}";
    /// <returns>Gerät und Fingerabdruck, null = keine gültige Kennung.</returns>
    public static (Guid Agent, string Thumbprint)? Parse(string? id)
        => id is { Length: 72 } && Guid.TryParseExact(id[..32], "N", out var agent) && id[32..].All(char.IsAsciiHexDigit) ? (agent, id[32..].ToUpperInvariant()) : null;

    public static IReadOnlyList<CertificateDto> Read(string? json)
    {
        try { return json is null ? [] : JsonSerializer.Deserialize<List<CertificateDto>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task<List<CertificateRow>> RowsAsync(BastionDbContext db, EffectiveAccess access, IReadOnlyCollection<Guid>? only, CancellationToken ct)
    {
        var devices = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.ServicesViewCertificates).Where(a => a.RemovalRequestedUtc == null);
        if (only is not null) devices = devices.Where(a => only.Contains(a.Id));
        var found = await (from a in devices
                           join s in db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AgentActions.SystemCertificates && s.DataJson != "[]") on a.Id equals s.AgentId
                           select new { a.Id, a.Hostname, a.OsPlatform, a.AgentVersion, Type = a.DeviceTypeOverride ?? a.DeviceType, Site = a.Site == null ? null : a.Site.Name, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name, s.DataJson, s.AtUtc }).ToListAsync(ct);
        var ids = found.Select(f => f.Id).ToList();
        var hidden = (await db.HiddenCertificates.AsNoTracking().Where(h => ids.Contains(h.AgentId)).ToListAsync(ct)).ToDictionary(h => (h.AgentId, h.Thumbprint), h => new HiddenCertificate(h.Reason, h.CreatedBy, h.CreatedUtc));
        var (now, rules, rows) = (time.GetUtcNow(), settings.Current, new List<CertificateRow>());
        foreach (var f in found)
        {
            var (manage, delete) = (access.Has(Permissions.CertificatesManageHide, f.CustomerId), access.Has(Permissions.CertificatesManageDelete, f.CustomerId));
            foreach (var group in Read(f.DataJson).GroupBy(c => c.Thumbprint, StringComparer.OrdinalIgnoreCase))
            {
                var c = Merge([.. group]);
                var (stand, thumbprint) = (rules.Judge(c, now), group.Key.ToUpperInvariant());
                var locked = Locked(c, f.OsPlatform, f.AgentVersion);
                rows.Add(new(IdOf(f.Id, thumbprint), f.Id, f.Hostname, f.Customer, f.CustomerId, f.Site, AgentEntity.IsServerLike(AgentEntity.Normalize(f.Type)), tracker.IsConnected(f.Id), c.Subject, c.Names, c.Issuer, c.Issuer == c.Subject, c.From, c.To, thumbprint,
                    [.. group.Select(x => x.Store).Distinct()], c.HasKey, c.Uses, c.Renew, c.RenewNote, c.Ca == true, c.Key, stand.Days, stand.State, stand.Tone, Life(c, now), hidden.GetValueOrDefault((f.Id, thumbprint)), manage, delete && locked is null, locked, !AgentFeatures.Supports(f.AgentVersion, AgentFeatures.RolesMinVersion), f.AtUtc));
            }
        }
        return [.. rows.OrderBy(r => r.To).ThenBy(r => r.Subject, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Device, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Dasselbe Zertifikat an mehreren Stellen: Was irgendwo bekannt ist, gilt überall.</summary>
    internal static CertificateDto Merge(IReadOnlyList<CertificateDto> same) => same.Count == 1 ? same[0] : same[0] with
    {
        HasKey = same.Any(c => c.HasKey == true) ? true : same[0].HasKey, Uses = same.All(c => c.Uses is null) ? null : [.. same.SelectMany(c => c.Uses ?? []).Distinct()],
        Renew = same.Select(c => c.Renew).FirstOrDefault(r => r is not null), RenewNote = same.Select(c => c.RenewNote).FirstOrDefault(r => r is not null),
    };

    private static int Life(CertificateDto c, DateTimeOffset now) => c.To <= c.From ? 100 : (int)Math.Clamp((now - c.From) / (c.To - c.From) * 100, 0, 100);

    /// <returns>Warum es sich nicht vom Gerät löschen lässt, null = es geht.</returns>
    internal static string? Locked(CertificateDto c, string platform, string agentVersion)
        => platform != "windows" ? "Das geht nur unter Windows. Hier gehört die Datei dem Programm, das sie angelegt hat."
            : !AgentFeatures.Supports(agentVersion, AgentFeatures.RolesMinVersion) ? $"Das braucht am Gerät mindestens Agent {AgentFeatures.RolesMinVersion}."
            : c.Ca == true ? "Es gehört zu einer Zertifizierungsstelle, an ihm hängen andere Zertifikate."
            : c.Uses is { Count: > 0 } ? "Es ist noch in Benutzung. Wechsle dort zuerst das Zertifikat."
            : c.Uses is null ? "Das Gerät kann nicht sicher sagen, ob es jemand benutzt. Deshalb bleibt es stehen." : null;
}
