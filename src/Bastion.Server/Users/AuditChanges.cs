using System.Collections;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.RustDesk;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Bastion.Server.Users;

/// <summary>Eine geänderte Angabe mit altem und neuem Wert, für die Einzelheiten im Activity Feed.</summary>
public sealed record AuditChange(string Name, string? Before, string? After);

/// <summary>
/// Merkt sich beim Speichern, was sich geändert hat (ab 0.70.3). Der nächste Protokolleintrag zum selben Ziel nimmt es mit, siehe <see cref="AuditLog"/>.
/// Es steht nur drin, was hier aufgeführt ist: Kennwörter, Schlüssel und Tokens tauchen so nie im Activity Feed auf.
/// </summary>
public static class AuditChanges
{
    /// <summary>Freitexte können Zugangsdaten enthalten. Vom Inhalt steht deshalb nichts im Activity Feed.</summary>
    private const string Secret = "\u0001";
    private const int MaxValue = 300, MaxChanges = 40;

    private static readonly Dictionary<Type, (Func<object, Guid?> Owner, (string Property, string Label, Func<string?, string?>? Text)[] Fields)> Known = new()
    {
        [typeof(CustomerEntity)] = (e => ((CustomerEntity)e).Id,
        [
            ("Name", "Name", null), ("Number", "Kundennummer", null), ("Matchcode", "Matchcode", null), ("Email", "E-Mail", null), ("Phone", "Telefon", null), ("Website", "Webseite", null),
            ("Street", "Straße", null), ("Zip", "PLZ", null), ("City", "Ort", null), ("Country", "Land", null), ("Tags", "Tags", null), ("InheritedTags", "Vererbte Tags", null),
            ("Notes", "Notiz", _ => Secret), ("MaintenanceUntilUtc", "Wartung bis", null), ("MaintenanceNote", "Grund der Wartung", null), ("InSetup", "In Einrichtung", null),
            ("AgentInterfaceJson", "Agent-Oberfläche", Interface), ("RemoteRuleJson", "Fernwartung", Remoting), ("DefenderRuleJson", "Windows Defender", v => Bastion.Server.Defender.DefenderRule.Parse(v).Describe()), ("RustDeskJson", "RustDesk", v => RustDeskRule.Parse(v)?.Describe() ?? "erbt"),
        ]),
        [typeof(SiteEntity)] = (e => ((SiteEntity)e).Id,
        [
            ("Name", "Name", null), ("Street", "Straße", null), ("AddressExtra", "Adresszusatz", null), ("Zip", "PLZ", null), ("City", "Ort", null), ("Country", "Land", null), ("Phone", "Telefon", null), ("Email", "E-Mail", null), ("Notes", "Notiz", _ => Secret), ("Tags", "Tags", null), ("InheritedTags", "Vererbte Tags", null), ("IsHeadquarters", "Hauptstandort", null),
            ("MaintenanceUntilUtc", "Wartung bis", null), ("MaintenanceNote", "Grund der Wartung", null), ("InSetup", "In Einrichtung", null), ("AgentInterfaceJson", "Agent-Oberfläche", Interface), ("RemoteRuleJson", "Fernwartung", Remoting), ("DefenderRuleJson", "Windows Defender", v => Bastion.Server.Defender.DefenderRule.Parse(v).Describe()),
        ]),
        [typeof(AgentEntity)] = (e => ((AgentEntity)e).Id,
        [
            ("Hostname", "Name", null), ("Tags", "Tags", null), ("OfflineMonitoring", "Offline-Überwachung", null), ("DeviceTypeOverride", "Geräteart", v => v ?? "automatisch"),
            ("MaintenanceUntilUtc", "Wartung bis", null), ("MaintenanceNote", "Grund der Wartung", null), ("AgentInterfaceJson", "Agent-Oberfläche", Interface), ("RemoteRuleJson", "Fernwartung", Remoting), ("DefenderRuleJson", "Windows Defender", v => Bastion.Server.Defender.DefenderRule.Parse(v).Describe()),
        ]),
        [typeof(NetworkDeviceEntity)] = (e => ((NetworkDeviceEntity)e).Id,
        [
            ("Name", "Name", null), ("Host", "Adresse", null), ("WebPort", "Port der Weboberfläche", null), ("Ping", "Ping", null), ("Snmp", "SNMP", null), ("SnmpVersion", "SNMP-Version", null), ("SnmpPort", "SNMP-Port", null),
            ("SnmpUser", "SNMP-Benutzer", null), ("Tr064", "TR-064", null), ("Tr064User", "TR-064-Benutzer", null), ("Ssh", "SSH", null), ("SshPort", "SSH-Port", null), ("SshUser", "SSH-Benutzer", null), ("SshHostKey", "SSH-Schlüssel des Geräts", null), ("SshOldMethods", "Alte SSH-Verfahren zulassen", null),
            ("AutoRefresh", "Regelmäßig abfragen", null), ("RefreshMinutes", "Abstand in Minuten", null),
            ("SnmpWalkMax", "Walk-Grenze", null), ("SnmpWalkVendor", "Hersteller-OIDs mitlesen", null),
            ("Secrets", "Zugangsdaten", _ => Secret), ("Tags", "Tags", null), ("Notes", "Notiz", _ => Secret), ("RemoteRuleJson", "Fernwartung", Remoting),
        ]),
        [typeof(CustomerContactEntity)] = (e => ((CustomerContactEntity)e).CustomerId,
        [
            ("Name", "Name", null), ("Position", "Position", null), ("Email", "E-Mail", null), ("Phone", "Telefon", null), ("Mobile", "Mobil", null), ("Notes", "Notiz", _ => Secret), ("IsPrimary", "Hauptansprechpartner", null),
        ]),
        [typeof(CustomerLinkEntity)] = (e => ((CustomerLinkEntity)e).CustomerId, [("Title", "Titel", null), ("Description", "Beschreibung", null), ("Url", "Adresse", _ => Secret)]),
        [typeof(DeviceLinkEntity)] = (e => ((DeviceLinkEntity)e).AgentId ?? ((DeviceLinkEntity)e).NetworkDeviceId, [("Title", "Titel", null), ("Description", "Beschreibung", null), ("Url", "Adresse", _ => Secret)]),
        [typeof(UserEntity)] = (e => ((UserEntity)e).Id,
        [
            ("Username", "Benutzername", null), ("DisplayName", "Name", null), ("Email", "E-Mail", null), ("Disabled", "Deaktiviert", null), ("RequireTwoFactor", "Zwei-Faktor Pflicht", null), ("TwoFactorExempt", "Von der Zwei-Faktor-Pflicht ausgenommen", null),
        ]),
        [typeof(RoleEntity)] = (e => ((RoleEntity)e).Id, [("Name", "Name", null), ("Description", "Beschreibung", null)]),
        [typeof(CustomFieldEntity)] = (e => ((CustomFieldEntity)e).Id,
        [
            ("Name", "Name", null), ("TechName", "Technischer Name", null), ("Targets", "Ziel", FieldTargets), ("InheritTo", "Vererbt an", FieldTargets), ("Options", "Einträge", null), ("Multiple", "Mehrere Werte", null),
            ("Required", "Pflichtfeld", null), ("Mask", "Eingabemaske", null), ("DefaultValue", "Standardwert", null), ("Description", "Beschreibung", null), ("ScriptWindows", "Skript für Windows", _ => Secret), ("ScriptUnix", "Skript für Linux und Mac", _ => Secret),
        ]),
        [typeof(AssignmentRuleEntity)] = (e => ((AssignmentRuleEntity)e).Id, [("Name", "Name", null), ("Active", "Aktiv", null), ("Priority", "Priorität", null), ("Tags", "Tags", null)]),
        [typeof(AiCommandEntity)] = (e => ((AiCommandEntity)e).Id,
        [
            ("Name", "Name", null), ("Description", "Beschreibung", null), ("AiAllowed", "KI-Freigabe", null), ("Changes", "Ändert etwas", null), ("Seconds", "Höchstdauer in Sekunden", null), ("WindowsShell", "Windows-Skript läuft mit", null),
            ("WindowsScript", "Skript für Windows", _ => Secret), ("LinuxScript", "Skript für Linux", _ => Secret), ("MacScript", "Skript für macOS", _ => Secret),
        ]),
        [typeof(ScriptEntity)] = (e => ((ScriptEntity)e).Id, [("Name", "Name", null), ("Description", "Beschreibung", null), ("ForChecks", "Einsatz Monitoring", null), ("ForJobs", "Einsatz Job", null), ("ForWorkflows", "Einsatz Workflow", null)]),
        [typeof(ScriptCategoryEntity)] = (e => ((ScriptCategoryEntity)e).Id, [("Name", "Name", null)]),
        [typeof(ScriptSourceEntity)] = (e => ((ScriptSourceEntity)e).Id, [("Name", "Name", null), ("Repository", "Repository", null), ("Branch", "Zweig", null), ("Path", "Ordner", null), ("Daily", "Täglich nachsehen", null)]),
        [typeof(InstallTokenEntity)] = (e => ((InstallTokenEntity)e).Id, [("ExpiresUtc", "Gültig bis", null), ("MaxEnrollments", "Höchstens Geräte", null), ("Note", "Notiz", null)]),
    };

    internal static List<(Guid? Owner, AuditChange Change)> Collect(ChangeTracker tracker)
    {
        List<(Guid? Owner, AuditChange Change)> list = [];
        foreach (var entry in tracker.Entries())
        {
            if (entry.State != EntityState.Modified || !Known.TryGetValue(entry.Entity.GetType(), out var known)) continue;
            var owner = known.Owner(entry.Entity);
            foreach (var (property, label, text) in known.Fields)
            {
                var p = entry.Property(property);
                if (!p.IsModified) continue;
                string? before = Text(p.OriginalValue), after = Text(p.CurrentValue);
                if (before == after) continue;
                // Der Standardwert eines Passwortfelds ist selbst ein Kennwort.
                if (entry.Entity is CustomFieldEntity { Type: "password" } && property == nameof(CustomFieldEntity.DefaultValue)) (before, after) = (string.IsNullOrEmpty(before) ? "leer" : "vorhanden", string.IsNullOrEmpty(after) ? "entfernt" : "geändert");
                else if (text is not null)
                {
                    string? was = text(before), now = text(after);
                    (before, after) = now == Secret ? (string.IsNullOrEmpty(before) ? "leer" : "vorhanden", string.IsNullOrEmpty(after) ? "entfernt" : "geändert") : (was, now);
                    if (before == after) continue;
                }
                list.Add((owner, new(label, before, after)));
            }
            if (entry.Entity is CustomerEntity && entry.Property(nameof(CustomerEntity.CompanyJson)) is { IsModified: true } company)
                list.AddRange(Company((string?)company.OriginalValue, (string?)company.CurrentValue).Select(c => (owner, c)));
        }
        return list;
    }

    /// <summary>Speichert, was in die Spalte gehört; null, wenn sich nichts geändert hat.</summary>
    internal static string? ToJson(IEnumerable<AuditChange> changes)
    {
        var list = changes.Where(c => (c.Before ?? "") != (c.After ?? "")).Take(MaxChanges).Select(c => new AuditChange(c.Name, Clip(c.Before), Clip(c.After))).ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list, JsonSerializerOptions.Web);
    }

    public static IReadOnlyList<AuditChange> Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return JsonSerializer.Deserialize<List<AuditChange>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string? Clip(string? v) => v is { Length: > MaxValue } ? v[..MaxValue] + " …" : v;

    private static string? Text(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "ja" : "nein",
        DateTimeOffset t => t.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable list => string.Join(", ", list.Cast<object>()),
        _ => value.ToString(),
    };

    private static string Interface(string? json) => InterfaceRule.Parse(json) is { } rule ? Pages.Settings.AgentInterfaceModel.Describe(rule) : "erbt";
    private static string Remoting(string? json) => RemoteRule.Parse(json) is { } rule ? rule.Describe() : "erbt";
    private static string FieldTargets(string? list) => CustomFieldRules.TargetText(new() { Targets = [.. (list ?? "").Split(", ")] });

    private static readonly (string Label, Func<CompanyData, string> Value)[] CompanyFields =
    [
        ("Firmierung", c => c.LegalName), ("Rechtsform", c => c.LegalForm), ("Straße (Impressum)", c => c.ImprintStreet), ("PLZ (Impressum)", c => c.ImprintZip), ("Ort (Impressum)", c => c.ImprintCity), ("Land (Impressum)", c => c.ImprintCountry),
        ("Registergericht", c => c.RegisterCourt), ("Registernummer", c => c.RegisterNumber), ("USt-IdNr.", c => c.VatId), ("Steuernummer", c => c.TaxNumber), ("Geschäftsführung", c => c.Managers),
        ("E-Mail (Impressum)", c => c.ImprintEmail), ("Telefon (Impressum)", c => c.ImprintPhone), ("Webseite (Impressum)", c => c.ImprintWebsite), ("Farbe", c => c.BrandColor),
        ("Überschrift 1", c => c.Heading1), ("Text 1", c => c.Text1), ("Überschrift 2", c => c.Heading2), ("Text 2", c => c.Text2), ("Überschrift 3", c => c.Heading3), ("Text 3", c => c.Text3),
    ];

    private static IEnumerable<AuditChange> Company(string? before, string? after)
    {
        var (old, now) = (CompanyData.Parse(before), CompanyData.Parse(after));
        return CompanyFields.Where(f => f.Value(old) != f.Value(now)).Select(f => new AuditChange(f.Label, f.Value(old), f.Value(now)));
    }
}
