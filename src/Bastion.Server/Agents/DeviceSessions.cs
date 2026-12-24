using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Wer am Gerät angemeldet ist, so wie sessions.js es anzeigt (ab 0.70.4).</summary>
/// <param name="Kind">active, locked, disconnected, empty (an, aber niemand angemeldet) oder null (Gerät nicht online oder Agent zu alt).</param>
/// <param name="Since">Seit wann, bei „active“ immer null.</param>
/// <param name="Users">Alle Angemeldeten, die wichtigsten zuerst.</param>
/// <param name="Last">Zuletzt angemeldeter Benutzer, wenn gerade niemand da ist oder es nicht bekannt ist.</param>
public sealed record SessionView(string? Kind, DateTimeOffset? Since, IReadOnlyList<SessionUserView> Users, string? Last, string? Note = null);
/// <param name="Name">Ohne Domäne, für die Spalte.</param>
public sealed record SessionUserView(string User, string Name, string State, DateTimeOffset? Since);

/// <summary>Speichert nur den aktuellen Stand, keinen Verlauf.</summary>
public static class DeviceSessions
{
    public static SessionView View(AgentEntity a, bool online)
    {
        var last = string.IsNullOrEmpty(a.LastUser) ? null : a.LastUser;
        if (!online) return new(null, null, [], last);
        if (!AgentFeatures.Supports(a.AgentVersion, AgentFeatures.SessionsMinVersion)) return new(null, null, [], last, $"Braucht am Gerät mindestens Agent {AgentFeatures.SessionsMinVersion}");
        if (Parse(a.SessionsJson) is not { } now) return new(null, null, [], last, "Noch nicht gemeldet");
        var users = now.Users.Select(u => new SessionUserView(u.User, Short(u.User), u.State, u.State == SessionStates.Active ? null : u.Since)).ToList();
        return users.Count > 0 ? new(users[0].State, users[0].Since, users, null) : new("empty", now.EmptySince, [], last);
    }

    public static DeviceSessionsDto? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<DeviceSessionsDto>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>„FIRMA\anna“ und „anna@firma.example“ → „anna“.</summary>
    public static string Short(string account) => account.Split('\\')[^1].Split('@')[0] is { Length: > 0 } name ? name : account;

    public static async Task SaveAsync(BastionDbContext db, Guid id, DeviceSessionsDto? report, DateTimeOffset now, CancellationToken ct)
    {
        if (report?.Users is null || await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.SessionsJson, a.BootTimeUtc }).FirstOrDefaultAsync(ct) is not { } known) return;
        var next = Merge(Parse(known.SessionsJson), report, now);
        var json = JsonSerializer.Serialize(next);
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.SessionsJson, json), ct);
        // „Zuletzt angemeldet“ soll nicht bis zum nächsten Inventar warten.
        if (next.Users.Count > 0)
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastUser, next.Users[0].User).SetProperty(a => a.LastUserSeenUtc, now), ct);
    }

    /// <summary>Was der Agent nach einem Neustart nicht mehr weiß, steht oft noch hier: Hat sich am Zustand nichts geändert, gilt der Zeitpunkt von vorher.</summary>
    internal static DeviceSessionsDto Merge(DeviceSessionsDto? before, DeviceSessionsDto report, DateTimeOffset now)
    {
        DateTimeOffset? Past(DateTimeOffset? t) => t is { } v ? (v > now ? now : v).ToUniversalTime() : null;
        var users = report.Users.Where(u => u is { User.Length: > 0 } && SessionStates.All.Contains(u.State)).Take(DeviceSessionsDto.Max)
            .Select(u => new DeviceSessionDto(AgentHub.Clip(u.User, 255), u.State, Past(u.Since) ?? before?.Users.FirstOrDefault(x => x.State == u.State && string.Equals(x.User, u.User, StringComparison.OrdinalIgnoreCase))?.Since)).ToList();
        if (users.Count > 0) return new(users, null);
        // War auch vorher niemand da, zählt der frühere Zeitpunkt, selbst wenn das Gerät dazwischen neu gestartet ist.
        return new([], before is { Users.Count: 0, EmptySince: { } since } ? since : Past(report.EmptySince));
    }
}
