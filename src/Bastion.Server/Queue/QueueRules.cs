using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Queue;

/// <summary>
/// Welche Aufträge sich für ein Gerät vormerken lassen, das gerade offline ist, und ob sie beim Ausführen noch passen.
/// Vormerken geht nur, was für sich steht und auch später noch dasselbe bedeutet. Fernwartung, Taskmanager, Dateien und alles,
/// wobei jemand zusehen muss, gehören nicht dazu. Neu starten auch nicht (ab 0.96.0): Ein ausgeschaltetes Gerät startet beim Einschalten ohnehin frisch. Die Firewall ganz ein- oder ausschalten auch nicht: Das schneidet im Zweifel die Verbindung ab.
/// </summary>
public static class QueueRules
{
    public static bool Allows(string kind, IReadOnlyDictionary<string, string> args)
    {
        var op = args.GetValueOrDefault("op");
        return kind switch
        {
            AgentActions.LocalUserAction => op is "create" or "password" or "unlock" or "admin" or "enable" or "disable" or "delete",
            AgentActions.LocalGroups => op is "member" or "create" or "edit" or "delete",
            AgentActions.ServiceControl => op is "start" or "stop" or "restart" or "starttype" or "delete",
            AgentActions.AutostartAction => op is "toggle" or "run" or "delete" or "create" or "edit",
            AgentActions.FirewallAction => op is "rule" or "delete" or "add" or "edit",
            AgentActions.UpdateAction => op is "scan" or "install" or "extra" or "appinstall" or "appupgrade" or Reinstall.Op or "appuninstall" or "sourceinstall" or "wingetinstall" or "brewinstall",
            AgentActions.SoftwareUninstall or AgentActions.TimeZone => true,
            AgentActions.SystemAction => SystemOps.Find(args)?.Queue == true,
            AgentActions.RoleAction => ServerServices.Find(args.GetValueOrDefault("service"))?.Op(op) is { Later: true } role && role.Fields.All(f => f.Type != "secret"),
            _ => false,
        };
    }

    /// <summary>Liste, in der steht, worauf sich der Auftrag bezieht. null = keine nötig.</summary>
    public static string? SourceOf(string kind) => kind switch
    {
        AgentActions.LocalUserAction => AgentActions.LocalUsers,
        AgentActions.ServiceControl => AgentActions.Services,
        AgentActions.AutostartAction => AgentActions.Autostart,
        AgentActions.FirewallAction => AgentActions.Firewall,
        AgentActions.SoftwareUninstall => AgentActions.Software,
        _ => null,
    };

    /// <summary>Der Eintrag, um den es geht, ohne Angaben, die sich von selbst ändern. null = gibt es nicht.</summary>
    public static string? Find(string kind, IReadOnlyDictionary<string, string> args, string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        var (id, name) = (args.GetValueOrDefault("id") ?? "", args.GetValueOrDefault("name") ?? "");
        try
        {
            return kind switch
            {
                AgentActions.LocalUserAction => Read<LocalUsersDto>(json)?.Users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)) is { } u ? Write(new LocalUserDto(u.Name, null, u.Enabled, u.Admin, u.BuiltIn, null, null, null)) : null,
                AgentActions.ServiceControl => Read<List<ServiceDto>>(json)?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) is { } s ? Write(s with { Pid = 0, Description = null, DisplayName = "", Own = null }) : null,
                AgentActions.AutostartAction => AutostartDto.Parse(json)?.Items.FirstOrDefault(i => i.Id == id) is { } i ? Write(i with { Next = null, Last = null, Result = null, Failed = false, Running = false, Note = null }) : null,
                AgentActions.FirewallAction => FirewallDto.Parse(json)?.Rules.FirstOrDefault(r => r.Id == id) is { } r ? Write(r) : null,
                AgentActions.SoftwareUninstall => Read<List<SoftwareDto>>(json)?.FirstOrDefault(p => p.Id == id) is { } p ? Write(new { p.Id, p.Name }) : null,
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Was mit dem Auftrag geschehen soll. Text null = ausführen.</summary>
    public readonly record struct Verdict(bool Ok, string? Text)
    {
        public static readonly Verdict Run = new(true, null);
        /// <summary>Nicht mehr nötig, das Ziel ist schon erreicht.</summary>
        public static Verdict Already(string text) => new(true, text);
        public static Verdict Refuse(string text) => new(false, text);
    }

    /// <param name="seen">Der Eintrag beim Vormerken, null = stand damals nicht in der Liste oder sie fehlte.</param>
    /// <param name="now">Der Eintrag jetzt, null = gibt es nicht (mehr).</param>
    public static Verdict Check(string kind, IReadOnlyDictionary<string, string> args, string? seen, string? now)
    {
        var op = args.GetValueOrDefault("op");
        var on = args.GetValueOrDefault("on") == "1";
        switch (kind)
        {
            case AgentActions.LocalUserAction:
                var user = now is null ? null : Read<LocalUserDto>(now);
                if (op == "create") return user is null ? Verdict.Run : Verdict.Refuse("Einen Benutzer mit diesem Namen gibt es dort inzwischen schon.");
                if (user is null) return op == "delete" ? Verdict.Already("Der Benutzer war schon gelöscht.") : Verdict.Refuse("Den Benutzer gibt es dort nicht mehr.");
                var admin = args.GetValueOrDefault("admin") == "1";
                return op switch
                {
                    "enable" when user.Enabled => Verdict.Already("Der Benutzer war schon aktiv."),
                    "disable" when !user.Enabled => Verdict.Already("Der Benutzer war schon gesperrt."),
                    "admin" when user.Admin == admin => Verdict.Already(admin ? "Der Benutzer hatte die Admin-Rechte schon." : "Der Benutzer hatte keine Admin-Rechte mehr."),
                    _ => Verdict.Run,
                };
            case AgentActions.ServiceControl:
                if (now is null || Read<ServiceDto>(now) is not { } service) return op == "delete" ? Verdict.Already("Der Dienst war schon gelöscht.") : Verdict.Refuse("Den Dienst gibt es dort nicht mehr.");
                return op switch
                {
                    "start" when service.Status == "running" => Verdict.Already("Der Dienst lief schon."),
                    "stop" when service.Status == "stopped" => Verdict.Already("Der Dienst war schon gestoppt."),
                    "starttype" when service.StartType == args.GetValueOrDefault("type") => Verdict.Already("Der Starttyp war schon so eingestellt."),
                    _ => Verdict.Run,
                };
            case AgentActions.AutostartAction when op != "create":
                if (now is null) return op == "delete" ? Verdict.Already("Der Eintrag war schon gelöscht.") : Verdict.Refuse("Den Eintrag gibt es dort nicht mehr.");
                if (op == "toggle") return Read<AutostartEntryDto>(now)?.Enabled == on ? Verdict.Already(on ? "Der Eintrag war schon eingeschaltet." : "Der Eintrag war schon ausgeschaltet.") : Verdict.Run;
                return seen is not null && seen != now ? Changed("Der Eintrag") : Verdict.Run;
            case AgentActions.FirewallAction when op != "add":
                if (now is null) return op == "delete" ? Verdict.Already("Die Regel war schon gelöscht.") : Verdict.Refuse("Die Regel gibt es dort nicht mehr.");
                if (op == "rule") return Read<FirewallRuleDto>(now)?.Enabled == on ? Verdict.Already(on ? "Die Regel war schon eingeschaltet." : "Die Regel war schon ausgeschaltet.") : Verdict.Run;
                return seen is not null && seen != now ? Changed("Die Regel") : Verdict.Run;
            case AgentActions.SoftwareUninstall:
                return now is null ? Verdict.Already("Das Programm war schon deinstalliert.") : Verdict.Run;
            default:
                return Verdict.Run;
        }
        static Verdict Changed(string what) => Verdict.Refuse($"{what} am Gerät wurde nach dem Vormerken geändert. Zur Sicherheit hat Bastion nichts getan, bitte neu ansehen.");
    }

    private static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web);
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
