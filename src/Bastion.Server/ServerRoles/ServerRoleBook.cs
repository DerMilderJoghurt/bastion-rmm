using System.Text.Json;
using Bastion.Server.ActiveDirectory;
using Bastion.Server.Agents;
using Bastion.Server.Backups;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.ServerRoles.Services;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.ServerRoles;

/// <summary>Überschriften im Menü des Reiters „Serverrollen“, in dieser Reihenfolge.</summary>
public static class RoleGroups
{
    public const string Directory = "Verzeichnis und Netzwerk", Files = "Dateien und Drucken", Apps = "Anwendungen", Virtual = "Virtualisierung", Backup = "Datensicherung", Windows = "Windows";
    public static readonly string[] All = [Directory, Files, Apps, Virtual, Backup, Windows];
}

/// <summary>Zustand in einem kurzen Satz, für die Kachel auf der Übersicht und den Punkt im Menü.</summary>
/// <param name="Tone">Leer = in Ordnung, <see cref="Warn"/> oder <see cref="Bad"/>.</param>
public sealed record RoleStand(string Text, string Tone = "")
{
    public const string Warn = "warn", Bad = "bad";
}

/// <summary>Was über das Gerät bekannt ist. Alles gespeichert, also auch da, wenn es offline ist.</summary>
/// <param name="Saved">Gespeicherte Stände der Arten aus <see cref="ServerRole.Kinds"/>.</param>
/// <param name="Backups">Ausgewertete Sicherungen. Ob eine zu alt ist, steht nur im Verlauf.</param>
public sealed record RoleSource(AgentEntity Agent, AgentHealthDto? Health, IReadOnlyDictionary<string, string> Saved, BackupState? Backups = null)
{
    /// <summary>Meldet das Gerät diesen Dienst aus <see cref="ServerServices"/>? Ältere Agents kennen sie nicht.</summary>
    public bool Runs(string service) => Health?.Roles?.Contains(service) == true;
    public RoleStand? Stand(ServerService service) => ServiceInsights.Stand(service, Saved.GetValueOrDefault(service.Kind), DateTimeOffset.UtcNow);

    /// <summary>Gespeicherter Stand einer Art; null = noch keiner da oder unlesbar.</summary>
    public T? Read<T>(string kind) where T : class
    {
        if (!Saved.TryGetValue(kind, out var json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); } catch (JsonException) { return null; }
    }
}

/// <summary>Ein Eintrag im Reiter „Serverrollen“.</summary>
/// <param name="Key">Steht in der Adresse (?tab=…) und ändert sich nie, sonst brechen Lesezeichen und Verweise.</param>
/// <param name="Permission">Ohne dieses Recht gibt es den Eintrag für den Benutzer nicht.</param>
/// <param name="View">Teilansicht unter Pages/Devices, bekommt das DetailsModel.</param>
/// <param name="Kinds">Arten, deren gespeicherter Stand für <paramref name="Here"/> und <paramref name="Stand"/> gebraucht wird.</param>
/// <param name="Here">Läuft das auf dem Gerät?</param>
/// <param name="Stand">Zustand; null = noch kein Stand da.</param>
/// <param name="OwnTree">Der Inhalt hat links selbst einen Baum: Das Menü ist dann ab Werk eingeklappt.</param>
public sealed record ServerRole(string Key, string Title, string Group, string Icon, string Permission, string View, string[] Kinds, Func<RoleSource, bool> Here, Func<RoleSource, RoleStand?> Stand, bool OwnTree = false)
{
    /// <summary>Schlüssel in <see cref="ServerServices"/>, wenn der Inhalt von dort kommt (ab 0.105.0).</summary>
    public string? Service { get; init; }
    /// <summary>Diesen Auftrag muss der kleine Agent können, damit es den Eintrag dort gibt.</summary>
    public string Needs => Service is null ? Kinds[0] : AgentActions.RoleList;
}

public sealed record ShownRole(ServerRole Role, RoleStand? Stand)
{
    public string Tone => Stand?.Tone ?? "";
    /// <summary>Hinweis am Punkt des Reiters, schon in der Sprache der Oberfläche.</summary>
    public string Tip => $"{Texts.Say(Role.Title)}: {Texts.Say(Stand?.Text)}";
}

/// <summary>
/// Reiter „Serverrollen“ am Gerät: alles, was auf einem Server läuft und sich verwalten lässt, unter einem Reiter mit Menü links.
/// Ein neuer Dienst braucht nur eine Zeile in <see cref="All"/> und seine Teilansicht, Menü, Kachel, Punkt am Reiter, Suche, API und MCP kommen von hier.
/// </summary>
public static class ServerRoleBook
{
    public const string Title = "Serverrollen", Icon = "M3 4h18v7H3zM3 13h18v7H3zM7 7.5h.01M7 16.5h.01M11 7.5h6M11 16.5h6";
    /// <summary>Überschrift dort, wo das Gerät kein Server ist: Dann hat jeder Eintrag seinen eigenen Reiter (ab 0.106.0).</summary>
    public const string PcTitle = "Auf diesem Gerät";
    public static string TitleFor(AgentEntity agent) => agent.ServerLike ? Title : PcTitle;
    /// <summary>?tab=server öffnet den Eintrag, der gerade am wichtigsten ist.</summary>
    public const string AnyKey = "server";

    private const string Database = "M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3";

    public static readonly IReadOnlyList<ServerRole> All =
    [
        new("ad", "Active Directory", RoleGroups.Directory, "M12 3l9 16H3zM12 9v5M9 19v-3h6v3", Permissions.Any.AdView, "_AdTab",
            [AdKinds.Base, AdKinds.Replication], s => s.Saved.ContainsKey(AdKinds.Base), Domain, OwnTree: true),
        new("entra", "Entra Connect", RoleGroups.Directory, "M7 18a4.5 4.5 0 0 1-.6-8.96 5.5 5.5 0 0 1 10.8 1.2A3.9 3.9 0 0 1 17 18zM9.5 13.5l1.8 1.8 3.4-3.6", Permissions.EntraView, "_EntraTab",
            [AdKinds.Entra], s => s.Saved.ContainsKey(AdKinds.Entra), Entra),
        Of(ServerServices.Dhcp, RoleGroups.Directory, "M4 5h16v5H4zM12 10v4M6 18v-4h12v4M4 18h4v2H4zM16 18h4v2h-4zM10 18h4v2h-4z"),
        Of(ServerServices.Dns, RoleGroups.Directory, "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18"),
        Of(ServerServices.Ca, RoleGroups.Directory, "M4 4h16v11H4zM8 8h8M8 11h5M14 15v6l2.5-1.5L19 21v-6"),
        Of(ServerServices.Files, RoleGroups.Files, "M3 6h7l2 2h9v11H3zM8 13h8", "fileserver"),
        Of(ServerServices.Print, RoleGroups.Files, "M7 9V4h10v5M6 17H4v-7h16v7h-2M7 14h10v6H7z", "printserver"),
        Of(ServerServices.Mssql, RoleGroups.Apps, Database),
        Of(ServerServices.Postgres, RoleGroups.Apps, Database),
        Of(ServerServices.Mysql, RoleGroups.Apps, Database),
        Of(ServerServices.Exchange, RoleGroups.Apps, "M3 5h18v14H3zM3 6l9 7 9-7"),
        Of(ServerServices.Web, RoleGroups.Apps, "M3 4h18v16H3zM3 9h18M6 6.5h.01M9 6.5h.01"),
        new("sessions", "Terminalserver", RoleGroups.Apps, "M3 4h18v12H3zM8 20h8M12 16v4M12 10a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM8.5 13.5a3.5 3.5 0 0 1 7 0", Permissions.TerminalView, "_SessionsRole",
            [AgentActions.TerminalSessions, ServerServices.Rds.Kind], s => s.Health?.TerminalServer == true, Sessions),
        Of(ServerServices.Wsus, RoleGroups.Apps, "M12 3v12M7 10l5 5 5-5M4 17v4h16v-4"),
        Of(ServerServices.Cluster, RoleGroups.Virtual, "M4 4h6v5H4zM14 4h6v5h-6zM9 15h6v5H9zM7 9v3h10V9M12 12v3"),
        new("hyperv", "Hyper-V", RoleGroups.Virtual, "M4 4h16a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2zM8 21h8M12 17v4M7 9h4M7 12h7", Permissions.HyperVView, "_HyperVRole",
            [AgentActions.HyperVList, ServerServices.Replica.Kind], s => s.Health?.HyperV == true, HyperV),
        new("proxmox", "Proxmox", RoleGroups.Virtual, "M4.5 3h15A1.5 1.5 0 0 1 21 4.5v4a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 8.5v-4A1.5 1.5 0 0 1 4.5 3zM4.5 14h15a1.5 1.5 0 0 1 1.5 1.5v4a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 19.5v-4A1.5 1.5 0 0 1 4.5 14zM7 6.5h.01M7 17.5h.01M11 6.5h6M11 17.5h6", Permissions.ProxmoxView, "_VirtTab",
            [AgentActions.ProxmoxList], s => s.Health?.Proxmox == true, Proxmox),
        new("docker", "Docker", RoleGroups.Virtual, "M3 12h18c0 4-3 8-9 8s-9-4-9-8zM5 12V9h3v3M8 12V9h3v3M11 12V9h3v3M8 9V6h3v3M11 9V6h3v3M14 12V9h3v3M19 10c1-1 2-1 3-.5", Permissions.DockerView, "_VirtTab",
            [AgentActions.DockerList], s => s.Health?.Docker == true, Docker),
        new("backup", "Backup", RoleGroups.Backup, "M4 5h16v5H4zM4 10v9h16v-9M9 14h6", Permissions.ServicesViewBackups, "_BackupTab",
            [BackupAreas.Jobs, BackupAreas.Space], s => AreaRows.Any(s.Saved.GetValueOrDefault(BackupAreas.Jobs)) || AreaRows.Any(s.Saved.GetValueOrDefault(BackupAreas.Space)), Backup),
        new("roles", "Rollen & Features", RoleGroups.Windows, "M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM17.5 14v7M14 17.5h7", Permissions.RolesView, "_InventoryTab",
            [AgentActions.Roles], s => s.Health?.Server == true, Features),
    ];

    /// <summary>Ein Dienst, dessen Inhalt ganz aus seiner Beschreibung entsteht.</summary>
    private static ServerRole Of(ServerService service, string group, string icon, string? key = null)
        => new(key ?? service.Key, service.Title, group, icon, ServiceRights.View(service.Key), "_ServiceRole", [service.Kind], s => s.Runs(service.Key), s => s.Stand(service)) { Service = service.Key };

    /// <summary>Eintrag im Menü, in dem ein Dienst steht.</summary>
    public static string? TabOf(string service) => service switch { "rds" => "sessions", "replica" => "hyperv", _ => All.FirstOrDefault(r => r.Service == service)?.Key };

    public static ServerRole? Find(string? key) => All.FirstOrDefault(r => r.Key == key);

    /// <summary>Die Einträge dieses Geräts, sortiert wie im Menü.</summary>
    /// <param name="may">Darf der Benutzer das an diesem Gerät?</param>
    public static async Task<IReadOnlyList<ShownRole>> ForAsync(BastionDbContext db, AgentEntity agent, Func<string, bool> may, CancellationToken ct)
    {
        var allowed = All.Where(r => may(r.Permission) && Can(agent, r.Needs)).ToList();
        if (allowed.Count == 0) return [];
        var kinds = allowed.SelectMany(r => r.Kinds).Distinct().ToArray();
        var saved = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && kinds.Contains(s.Kind)).ToDictionaryAsync(s => s.Kind, s => s.DataJson, ct);
        if (agent.RolesJson is { } roles) saved[AgentActions.Roles] = roles;
        var backups = saved.ContainsKey(BackupAreas.Jobs) ? (await BackupCache.ReadAsync(db, [agent.Id], ct)).GetValueOrDefault(agent.Id).State : null;
        return Of(allowed, new RoleSource(agent, HealthStore.Parse(agent.HealthJson), saved, backups));
        // Bereiche („sys.…“) holt der Agent alle mit derselben Abfrage.
        static bool Can(AgentEntity agent, string kind) => SmallAgents.Can(agent, AgentActions.SystemKinds.Contains(kind) ? AgentActions.SystemList : kind);
    }

    internal static IReadOnlyList<ShownRole> Of(IEnumerable<ServerRole> roles, RoleSource source)
        => [.. roles.Where(r => r.Here(source)).OrderBy(r => Array.IndexOf(RoleGroups.All, r.Group)).Select(r => new ShownRole(r, r.Stand(source)))];

    private static int Rank(ShownRole r) => r.Tone switch { RoleStand.Bad => 0, RoleStand.Warn => 1, _ => 2 };
    /// <summary>Kacheln auf der Übersicht: Probleme zuerst, sonst wie im Menü.</summary>
    public static IEnumerable<ShownRole> ByUrgency(IEnumerable<ShownRole> roles) => roles.OrderBy(Rank);
    /// <summary>Punkt am Reiter: der schlimmste Zustand; null = alles in Ordnung.</summary>
    public static ShownRole? Worst(IEnumerable<ShownRole> roles) => ByUrgency(roles).FirstOrDefault(r => r.Tone.Length > 0);

    /// <summary>Reiter am Gerät: auf Servern einer für alles, auf PCs je Eintrag ein eigener. Ein PC ist kein Server, auch wenn dort Backup oder Hyper-V läuft.</summary>
    public static IEnumerable<(string Key, string Title)> Tabs(AgentEntity agent, IReadOnlyList<ShownRole> roles)
        => roles.Count == 0 ? [] : agent.ServerLike ? [(AnyKey, Title)] : roles.Select(r => (r.Role.Key, r.Role.Title));

    // ---- Zustand ----
    private static RoleStand? Domain(RoleSource s)
    {
        if (s.Read<AdBaseDto>(AdKinds.Base) is not { } d) return null;
        if (AdViews.Broken(s.Read<AdReplicationDto>(AdKinds.Replication)) is { Count: > 0 } broken) return new($"{broken[0].From} gleicht sich nicht mehr ab", RoleStand.Bad);
        if (d.Controllers.FirstOrDefault(c => c.Reachable == false) is { } down) return new($"{AdViews.HostName(down.Name)} antwortet nicht", RoleStand.Bad);
        if (d.Services.FirstOrDefault(x => !x.Value.Equals("Running", StringComparison.OrdinalIgnoreCase)) is { Key: { } service }) return new($"Der Dienst „{service}“ läuft nicht", RoleStand.Bad);
        return d.Locks.Select(l => l.Sam).Distinct(StringComparer.OrdinalIgnoreCase).Count() switch { 0 => new(d.Domain), 1 => new("1 Konto ist gesperrt", RoleStand.Warn), var n => new($"{n} Konten sind gesperrt", RoleStand.Warn) };
    }

    private static RoleStand? Entra(RoleSource s)
    {
        if (s.Read<EntraSyncDto>(AdKinds.Entra) is not { } e) return null;
        var state = EntraViews.State(e, DateTimeOffset.UtcNow);
        if (state.Tone is RoleStand.Bad or RoleStand.Warn) return new(state.Text, state.Tone);
        return e.Errors?.Count switch { null or 0 => new(EntraViews.TooOld(e) ? "Update nötig" : state.Text, EntraViews.TooOld(e) ? RoleStand.Warn : ""), 1 => new("1 Objekt kommt nicht in Entra an", RoleStand.Bad), var n => new($"{n} Objekte kommen nicht in Entra an", RoleStand.Bad) };
    }

    private static RoleStand? Sessions(RoleSource s) => s.Runs(ServerServices.Rds.Key) && s.Stand(ServerServices.Rds) is { } stand ? stand : s.Read<List<TerminalSessionDto>>(AgentActions.TerminalSessions) is not { } list ? null
        : new(list.Count switch { 0 => "Niemand angemeldet", 1 => "1 Benutzer angemeldet", var n => $"{n} Benutzer angemeldet" });

    /// <summary>Hängt die Replikation, ist das wichtiger als die Zahl der laufenden VMs.</summary>
    private static RoleStand? HyperV(RoleSource s) => s.Runs(ServerServices.Replica.Key) && s.Stand(ServerServices.Replica) is { Tone.Length: > 0 } trouble ? trouble : Vms(s);

    private static RoleStand? Vms(RoleSource s) => s.Read<List<VmDto>>(AgentActions.HyperVList) is not { } list ? null
        : new(list.Count == 0 ? "Keine VMs" : $"{list.Count(v => v.State == "running")} von {list.Count} VMs laufen");

    private static RoleStand? Proxmox(RoleSource s)
    {
        if (s.Read<List<PveGuestDto>>(AgentActions.ProxmoxList) is not { } all) return null;
        var list = all.Where(g => !g.Template).ToList();
        return new(list.Count == 0 ? "Keine VMs und Container" : $"{list.Count(g => g.Status == "running")} von {list.Count} VMs und Containern laufen");
    }

    private static RoleStand? Docker(RoleSource s)
    {
        if (s.Read<List<ContainerDto>>(AgentActions.DockerList) is not { } list) return null;
        var ill = list.Where(c => c.State == "restarting" || c.State == "running" && c.Health == "unhealthy").ToList();
        return ill.Count switch
        {
            0 => new(list.Count == 0 ? "Keine Container" : $"{list.Count(c => c.State == "running")} von {list.Count} Containern laufen"),
            1 => new(ill[0].State == "restarting" ? $"Container {ill[0].Name} startet immer wieder neu" : $"Container {ill[0].Name} meldet ein Problem", RoleStand.Warn),
            var n => new($"{n} Container haben ein Problem", RoleStand.Warn),
        };
    }

    private static RoleStand? Backup(RoleSource s)
    {
        if (s.Backups is not { Jobs.Count: > 0 } saved) return s.Saved.ContainsKey(BackupAreas.Jobs) ? new("Kein Auftrag eingerichtet") : null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var jobs = saved.Jobs.Where(j => !j.IsManual).Select(j => BackupReading.At(j, now)).Where(j => j.State != "off").ToList();
        int Count(string state) => jobs.Count(j => j.State == state);
        if (jobs.FirstOrDefault(j => j.Fault is not null) is { } fault) return new($"{fault.Product} lässt sich nicht abfragen", RoleStand.Bad);
        if (Count("bad") is > 0 and var bad) return new(jobs.Count == 1 ? "Letzte Sicherung fehlgeschlagen" : $"{bad} von {jobs.Count} Jobs fehlgeschlagen", RoleStand.Bad);
        if (Count("old") is > 0) return new("Letzte gute Sicherung ist zu alt", RoleStand.Bad);
        if (Count("warn") is > 0 and var warn) return new(jobs.Count == 1 ? "Letzte Sicherung mit Warnung" : $"{warn} von {jobs.Count} Jobs mit Warnung", RoleStand.Warn);
        return new(jobs.Count == 0 ? "Kein aktiver Job" : Count("run") is > 0 and var run ? run == 1 ? "1 Sicherung läuft gerade" : $"{run} Sicherungen laufen gerade" : jobs.Count == 1 ? "Letzte Sicherung in Ordnung" : $"Alle {jobs.Count} Jobs in Ordnung");
    }

    private static RoleStand? Features(RoleSource s) => s.Read<List<RoleDto>>(AgentActions.Roles) is { } list ? new($"{list.Count} Einträge installiert") : null;
}
