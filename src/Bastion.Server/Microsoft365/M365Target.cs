using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>Was vom Sollzustand in einem Microsoft 365 anders gelten soll als ab Werk.</summary>
public sealed class M365TargetSettings
{
    /// <summary>Diese Punkte zählen hier nicht.</summary>
    public List<string> Off { get; set; } = [];
    public int MinAdmins { get; set; } = 2;
    public int MaxAdmins { get; set; } = 4;
}

/// <summary>Ein Punkt des Sollzustands.</summary>
/// <param name="Hint">Warum das wichtig ist.</param>
/// <param name="State">ok, bad, unknown oder off.</param>
/// <param name="Found">Wie es gerade ist.</param>
/// <param name="Where">Wo man es bei Microsoft einstellt.</param>
public sealed record M365TargetItem([property: AsIs] string Key, string Title, string Hint, [property: AsIs] string State, string Found, string Where)
{
    /// <summary>Um wen es geht, z. B. die Konten.</summary>
    public IReadOnlyList<string> Who { get; init; } = [];
}

/// <summary>Vergleicht ein Microsoft 365 mit dem Sollzustand (ab 0.116.0). Ändern muss man es bei Microsoft, Bastion zeigt nur die Abweichung.</summary>
public static class M365Target
{
    public const string Ok = "ok", Bad = "bad", Unknown = "unknown", Off = "off";
    private const string NotSaid = "Microsoft gibt das hier nicht heraus.", NotRead = "Noch nicht gelesen.";
    private static readonly string[] Needs = [M365Areas.Users, M365Areas.Security, M365Areas.Storage];

    /// <summary>Kennungen der Notfall-Admins.</summary>
    public static IReadOnlyList<string> Emergency(M365TenantEntity t) => M365Areas.Read<List<string>>(t.EmergencyJson);
    public static M365TargetSettings Settings(M365TenantEntity t) => M365Areas.Read<M365TargetSettings>(t.TargetJson);

    public static async Task<List<M365TargetItem>> LoadAsync(BastionDbContext db, M365TenantEntity t, CancellationToken ct)
    {
        var rows = await db.M365Areas.AsNoTracking().Where(a => a.TenantId == t.Id && Needs.Contains(a.Kind) && a.AtUtc != null).ToDictionaryAsync(a => a.Kind, a => a.DataJson, ct);
        T? Of<T>(string area) where T : class, new() => rows.TryGetValue(area, out var json) ? M365Areas.Read<T>(json) : null;
        return Judge(Of<M365Users>(M365Areas.Users), Of<M365Security>(M365Areas.Security), Of<M365Storage>(M365Areas.Storage), Emergency(t), Settings(t));
    }

    public static List<M365TargetItem> Judge(M365Users? users, M365Security? safe, M365Storage? storage, IReadOnlyList<string> emergency, M365TargetSettings settings)
    {
        List<M365TargetItem> all = [];
        void Add(string key, string title, string hint, string where, bool? good, string found, string missing, IEnumerable<string>? who = null) => all.Add(new(key, title, hint,
            settings.Off.Contains(key) ? Off : good is null ? Unknown : good.Value ? Ok : Bad, good is null ? missing : found, where) { Who = [.. (who ?? []).Take(50)] });
        var closed = safe is null ? NotRead : NotSaid;
        var rules = safe?.Policies?.Where(p => p is { State: "enabled", Everyone: true, AllApps: true }).ToList();

        // „Sicherheitsstandards“ sperren alte Anmeldungen und verlangen Mehrfaktor für alle, auch ohne eigene Regeln.
        var defaults = safe?.Defaults == true;
        bool? Rule(Func<M365Policy, bool> which) => safe is null ? null : defaults || rules?.Any(which) == true ? true : safe.Policies is null && !(safe.Defaults == false && safe.Closed.GetValueOrDefault(M365Reader.PolicyRight) == "license") ? null : false;
        string By(Func<M365Policy, bool> which, string none) => defaults ? "Die Sicherheitsstandards von Microsoft sind an." : rules?.FirstOrDefault(which) is { } p ? p.Excluded > 0 ? $"Regel „{p.Name}“, {p.Excluded} ausgenommen" : $"Regel „{p.Name}“" : none;
        static bool Old(M365Policy p) => p.Legacy && p.Controls.Contains("block");
        static bool Strong(M365Policy p) => !p.Legacy && (p.Controls.Contains("mfa") || p.Controls.Contains("strength"));
        const string Access = "Entra Admin Center › Schutz › Bedingter Zugriff";
        Add("mfa", "Mehrfaktor für alle Benutzer", "Ein gestohlenes Kennwort allein reicht dann nicht.", Access, Rule(Strong), By(Strong, "Keine Regel verlangt Mehrfaktor für alle Benutzer und alle Apps."), closed);
        var weak = safe?.Mfa?.Where(m => m is { Admin: true, Enabled: true, Registered: false }).ToList();
        Add("adminmfa", "Jeder Administrator hat Mehrfaktor eingerichtet", "Bei der nächsten Anmeldung könnte sonst ein Angreifer Mehrfaktor für sich einrichten.", "Entra Admin Center › Benutzer › Authentifizierungsmethoden", weak is null ? null : weak.Count == 0, weak?.Count is 0 ? "Alle haben es eingerichtet." : weak?.Count == 1 ? "1 Administrator ohne Mehrfaktor" : $"{weak?.Count} Administratoren ohne Mehrfaktor", closed, weak?.Select(m => m.Upn));
        Add("legacy", "Alte Anmeldeverfahren gesperrt", "Alte Programme können keinen Mehrfaktor. Angreifer probieren darüber Kennwörter durch.", Access, Rule(Old), By(Old, "Keine Regel sperrt alte Anmeldeverfahren."), closed);
        Add("smtp", "Senden mit Name und Kennwort aus (SMTP AUTH)", "Braucht meist nur noch ein alter Scanner. Einzelnen Postfächern lässt es sich weiter erlauben.", "Exchange Admin Center › Einstellungen › Nachrichtenfluss", safe?.SmtpAuth is { } on ? !on : null, safe?.SmtpAuth == true ? "Für alle Postfächer an" : "Aus", safe is null ? NotRead : "Exchange gibt das hier nicht heraus.");

        var b = safe?.Basics;
        Add("consent", "Fremde Apps nur mit Freigabe eines Administrators", "Sonst gibt ein Benutzer mit einem falschen Klick einer App Zugriff auf seine E-Mails.", "Entra Admin Center › Unternehmensanwendungen › Einwilligung und Berechtigungen", b is null ? null : !b.Consent, b?.Consent == true ? "Benutzer dürfen Apps selbst zustimmen." : "Nur Administratoren stimmen zu.", closed);
        Add("createapps", "Benutzer dürfen keine Apps anlegen", "Eigene Apps brauchen nur Entwickler.", "Entra Admin Center › Benutzer › Benutzereinstellungen", b is null ? null : !b.CreateApps, b?.CreateApps == true ? "Jeder Benutzer darf Apps anlegen." : "Nur Administratoren", closed);
        Add("invites", "Gäste laden keine weiteren Gäste ein", "Sonst wächst der Kreis, ohne dass es jemand merkt.", "Entra Admin Center › Externe Identitäten › Einstellungen für externe Zusammenarbeit", b is null ? null : b.Invites is not ("everyone" or ""), b?.Invites switch { "none" => "Niemand darf einladen.", "adminsAndGuestInviters" => "Nur Administratoren laden ein.", "adminsGuestInvitersAndAllMembers" => "Mitarbeiter und Administratoren laden ein.", _ => "Jeder darf einladen, auch Gäste." }, closed);
        Add("guests", "Gäste sehen weniger als Mitarbeiter", "Sonst kann ein Gast alle Benutzer und Gruppen auslesen.", "Entra Admin Center › Externe Identitäten › Einstellungen für externe Zusammenarbeit", b is null ? null : !b.GuestsLikeMembers, b?.GuestsLikeMembers == true ? "Gäste sehen so viel wie Mitarbeiter." : "Eingeschränkt", closed);

        var unread = users is null ? NotRead : NotSaid;
        var admins = users?.Admins.Where(a => a is { Global: true, Kind: "user" }).DistinctBy(a => a.Id).ToList();
        if (admins is { Count: 0 }) admins = null;
        var (min, max) = (settings.MinAdmins, settings.MaxAdmins);
        Add("admins", min == max ? $"Genau {min} globale Administratoren" : $"{min} bis {max} globale Administratoren", "Zu viele machen es Angreifern leicht. Mit nur einem sperrt sich der Kunde selbst aus.", "Entra Admin Center › Rollen und Administratoren", admins is null ? null : admins.Count >= min && admins.Count <= max, admins?.Count == 1 ? "1 globaler Administrator" : $"{admins?.Count} globale Administratoren", unread, admins?.Select(a => a.Upn ?? a.Name));
        var byId = users?.Users.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase) ?? [];
        var local = admins?.Where(a => byId.TryGetValue(a.Id, out var u) && u.Synced).ToList();
        Add("cloudadmins", "Globale Administratoren nur aus der Cloud", "Kommt so ein Konto aus dem Active Directory, übernimmt ein Angreifer im Firmennetz auch Microsoft 365.", "Entra Admin Center › Rollen und Administratoren", local is null ? null : local.Count == 0, local?.Count is 0 ? "Keiner kommt aus dem Active Directory." : local?.Count == 1 ? "1 kommt aus dem Active Directory" : $"{local?.Count} kommen aus dem Active Directory", unread, local?.Select(a => a.Upn ?? a.Name));
        var spare = users is null ? null : emergency.Where(byId.ContainsKey).Select(id => byId[id]).Where(u => u.Enabled).ToList();
        Add("emergency", "Ein Notfall-Admin ist benannt", "Mit diesem Konto kommt der Kunde noch hinein, wenn Mehrfaktor oder eine Regel alle anderen aussperrt.", "In Bastion: Benutzer › Administratoren, Rechtsklick auf das Konto", spare is null ? null : spare.Count > 0, spare?.Count is 0 ? "Kein Konto ist als Notfall-Admin markiert." : spare?.Count == 1 ? "1 Konto" : $"{spare?.Count} Konten", NotRead, spare?.Select(u => u.Upn));
        Add("sharing", "Freigaben nur für angemeldete Gäste", "Einen Link für jeden kann man weitergeben, und niemand sieht, wer ihn benutzt.", "SharePoint Admin Center › Richtlinien › Teilen", storage?.Sharing is null ? null : storage.Sharing != "anyone", storage?.Sharing switch { "anyone" => "Jeder mit dem Link", "guests" => "Neue und vorhandene Gäste", "existing" => "Nur vorhandene Gäste", _ => "Nur intern" }, storage is null ? NotRead : NotSaid);
        return all;
    }

    /// <summary>Alle Punkte, die sich ausschalten lassen.</summary>
    public static readonly IReadOnlyList<string> Keys = [.. Judge(null, null, null, [], new()).Select(i => i.Key)];

    public static string Write(object value) => JsonSerializer.Serialize(value, M365Areas.Json);
}
