using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Updates;
using Bastion.Server.Upkeep;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Search;

/// <param name="Href">Seite, auf der man es erledigt. Im Menü bekommt sie einen gelben Punkt.</param>
public sealed record SettingsHint(string Href, string Icon, string Title, string Text, string Button);

/// <summary>Was in den Einstellungen gerade auf jemanden wartet (ab 0.97.0): oben in der Übersicht und als Punkt im Menü. Jeder sieht nur, was er auch erledigen darf.</summary>
public sealed class SettingsHints(BastionDbContext db, UpdateChecks checks, AgentReleases releases, DemoMode demo, TimeProvider time)
{
    private IReadOnlyList<SettingsHint>? _loaded;

    public async Task<IReadOnlyList<SettingsHint>> LoadAsync(EffectiveAccess access, CancellationToken ct)
    {
        if (_loaded is not null) return _loaded;
        List<SettingsHint> list = [];
        if (access.HasGlobal(Permissions.SystemMaintainView) && (demo.Enabled ? DemoUpkeep.Report(time.GetUtcNow()).Bastion : await checks.NewerAsync(db, ct)) is { } newer)
            list.Add(new(SettingsMenu.Maintenance, "M12 3v11M7 10l5 5 5-5M4 20h16", $"Bastion {newer} ist verfügbar", $"Installiert ist die {AppInfo.Version}.", "Zur Wartung"));
        if (access.HasGlobal(Permissions.AgentsReleaseView) && releases.Waiting is { } agent)
        {
            var versions = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Select(a => a.AgentVersion).ToListAsync(ct);
            list.Add(new(SettingsMenu.AgentVersion, "M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 12l8-4.5M12 12v9M12 12L4 7.5", $"Agent {agent} wartet auf deine Freigabe", Older(versions, agent), "Zur Agent-Version"));
        }
        if (access.HasGlobal(Permissions.UsersManageLoginseen) && access.HasGlobal(Permissions.UsersViewLogins) && await LoginLog.OpenAsync(db, ct) is > 0 and var open)
            list.Add(new(SettingsMenu.Logins, "M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3M4 12h10M10 8l4 4-4 4", open == 1 ? "1 unbestätigter Fehlversuch" : $"{open} unbestätigte Fehlversuche", "Jemand hat versucht, sich mit falschen Daten anzumelden.", "Zu den Anmeldungen"));
        return _loaded = list;
    }

    /// <summary>Wie viele Geräte die neue Version noch nicht haben.</summary>
    internal static string Older(IEnumerable<string?> installed, string waiting)
    {
        var older = installed.OfType<string>().Where(v => v.Length > 0 && UpdateSignature.CompareVersions(v, waiting) < 0).ToList();
        return (older.Count, older.Distinct().Count()) switch
        {
            (0, _) => "",
            (1, _) => $"1 Gerät läuft noch mit {older[0]}.",
            (var n, 1) => $"{n} Geräte laufen noch mit {older[0]}.",
            var (n, _) => $"{n} Geräte laufen noch mit älteren Versionen.",
        };
    }
}
