using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Schreibt ins Protokoll. Wer und von wo kommt aus der aktuellen Anfrage.</summary>
public sealed class AuditLog(BastionDbContext db, IHttpContextAccessor http, TimeProvider time, ILogger<AuditLog> logger)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(365);

    public Task WriteAsync(string action, string target = "", string details = "", CancellationToken ct = default)
        => WriteAsAsync(UserAccess.GetUserId(http.HttpContext?.User), http.HttpContext?.User.Identity?.Name ?? "", action, target, details, ct);

    public async Task WriteAsAsync(Guid? userId, string userName, string action, string target = "", string details = "", CancellationToken ct = default)
    {
        var entry = new AuditEntity
        {
            TimeUtc = time.GetUtcNow(),
            UserId = userId,
            UserName = Clip(userName, 64),
            Action = Clip(action, 64),
            Target = Clip(target, 300),
            Details = Clip(details, 2000),
            Ip = Clip(http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "", 64),
        };
        // Aufrufer schreiben ins Protokoll, nachdem ihre eigenen Änderungen gespeichert sind.
        db.AuditLog.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Protokolleintrag {Action} konnte nicht gespeichert werden", action);
        }
        finally
        {
            db.Entry(entry).State = EntityState.Detached;
        }
        logger.LogInformation("Protokoll: {User} {Action} {Target} {Details}", userName, action, target, details);
    }

    public static Task<int> PruneAsync(BastionDbContext db, DateTimeOffset now)
        => db.AuditLog.Where(a => a.TimeUtc < now - Retention).ExecuteDeleteAsync();

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Anzeigenamen der Aktionen.</summary>
    public static string Describe(string action) => action switch
    {
        "login" => "Anmeldung",
        "login.failed" => "Anmeldung fehlgeschlagen",
        "login.locked" => "Konto vorübergehend gesperrt",
        "login.2fa.failed" => "Zweiter Faktor falsch",
        "logout" => "Abmeldung",
        "account.password" => "Eigenes Passwort geändert",
        "account.totp.enable" => "Authenticator-App eingerichtet",
        "account.totp.disable" => "Authenticator-App entfernt",
        "account.passkey.add" => "Passkey hinzugefügt",
        "account.passkey.remove" => "Passkey entfernt",
        "account.recovery" => "Wiederherstellungscodes neu erzeugt",
        "login.recovery" => "Mit Wiederherstellungscode angemeldet",
        "user.create" => "Benutzer angelegt",
        "user.update" => "Benutzer geändert",
        "user.password" => "Passwort gesetzt",
        "user.2fa.reset" => "2FA zurückgesetzt",
        "user.unlock" => "Sperre aufgehoben",
        "user.delete" => "Benutzer gelöscht",
        "user.groups" => "Gruppen geändert",
        "group.create" => "Gruppe angelegt",
        "group.update" => "Gruppe geändert",
        "group.members" => "Mitglieder geändert",
        "group.delete" => "Gruppe gelöscht",
        "permissions" => "Rechte geändert",
        "setup" => "Ersteinrichtung",
        "bootstrap" => "Admin aus Konfiguration übernommen",
        "recover" => "Admin wiederhergestellt (Konfiguration)",
        "remote.start" => "Fernwartung gestartet",
        "shell.start" => "Remote-Shell geöffnet",
        "files.start" => "Dateibrowser geöffnet",
        "files.download" => "Datei heruntergeladen",
        "files.upload" => "Datei hochgeladen",
        "files.mkdir" => "Ordner angelegt",
        "files.rename" => "Umbenannt",
        "files.attrs" => "Attribute geändert",
        "files.copy" => "Kopiert",
        "files.move" => "Verschoben",
        "files.zip" => "Als ZIP gepackt",
        "files.downloadzip" => "Als ZIP heruntergeladen",
        "files.delete" => "Gelöscht",
        "tunnel.open" => "URL im Agentennetz geöffnet",
        "events.view" => "Ereignisanzeige geöffnet",
        "registry.view" => "Registrierungs-Editor geöffnet",
        "registry.set" => "Registrierungswert gesetzt",
        "registry.delete" => "Registrierung gelöscht",
        "registry.createkey" => "Registrierungsschlüssel angelegt",
        "device.remove" => "Gerät entfernt",
        "device.uninstall" => "Agent-Deinstallation angefordert",
        "device.remove.cancel" => "Entfernen abgebrochen",
        "device.site" => "Standort geändert",
        "device.tags" => "Tags geändert",
        "assignment.create" => "Zuweisung angelegt",
        "customfield.create" => "Eigenes Feld angelegt",
        "customfield.update" => "Eigenes Feld geändert",
        "customfield.delete" => "Eigenes Feld gelöscht",
        "customfield.value" => "Eigenes Feld gesetzt",
        "customfield.category" => "Kategorie eigener Felder",
        "customfield.reveal" => "Passwort eines eigenen Felds eingeblendet",
        "assignment.update" => "Zuweisung geändert",
        "assignment.duplicate" => "Zuweisung dupliziert",
        "assignment.delete" => "Zuweisung gelöscht",
        "assignment.active" => "Zuweisung ein-/ausgeschaltet",
        "device.contact" => "Ansprechpartner geändert",
        "process.kill" => "Prozess beendet",
        "service.start" => "Dienst gestartet",
        "service.stop" => "Dienst gestoppt",
        "service.restart" => "Dienst neu gestartet",
        "software.uninstall" => "Software deinstalliert",
        "install.token" => "Installations-Token erzeugt",
        "localuser.create" => "Benutzer angelegt",
        "localuser.password" => "Kennwort zurückgesetzt",
        "localuser.admin" => "Admin-Rechte geändert",
        "localuser.enable" => "Benutzer aktiviert",
        "localuser.disable" => "Benutzer deaktiviert",
        "localuser.unlock" => "Benutzer entsperrt",
        "localuser.delete" => "Benutzer gelöscht",
        "updates.scan" => "Nach Updates gesucht",
        "updates.install" => "Updates installiert",
        "install.token.revoke" => "Installations-Token widerrufen",
        "install.token.delete" => "Installations-Token entfernt",
        "install.token.purge" => "Ungültige Installations-Tokens entfernt",
        "hyperv.start" => "VM gestartet",
        "hyperv.stop" => "VM ausgeschaltet",
        "hyperv.shutdown" => "VM heruntergefahren",
        "hyperv.pause" => "VM angehalten",
        "hyperv.resume" => "VM fortgesetzt",
        "hyperv.save" => "VM-Zustand gespeichert",
        "hyperv.checkpoint" => "Prüfpunkt angelegt",
        "hyperv.restore" => "VM auf Prüfpunkt zurückgesetzt",
        "hyperv.deletecheckpoint" => "Prüfpunkt gelöscht",
        "apps.appinstall" => "Software installiert",
        "apps.appupgrade" => "Software aktualisiert",
        "apps.appuninstall" => "Software deinstalliert",
        "apps.chocoinstall" => "Chocolatey installiert",
        "apps.wingetinstall" => "winget installiert",
        "apps.brewinstall" => "Homebrew installiert",
        "hyperv.console" => "Hyper-V-Konsole geöffnet",
        "proxmox.console" => "Proxmox-Konsole geöffnet",
        "docker.start" => "Container gestartet",
        "docker.stop" => "Container gestoppt",
        "docker.restart" => "Container neu gestartet",
        "docker.pause" => "Container angehalten",
        "docker.unpause" => "Container fortgesetzt",
        "proxmox.start" => "Proxmox-Gast gestartet",
        "proxmox.shutdown" => "Proxmox-Gast heruntergefahren",
        "proxmox.stop" => "Proxmox-Gast ausgeschaltet",
        "proxmox.reboot" => "Proxmox-Gast neu gestartet",
        "proxmox.suspend" => "Proxmox-Gast angehalten",
        "proxmox.resume" => "Proxmox-Gast fortgesetzt",
        "proxmox.snapshot" => "Snapshot angelegt",
        "proxmox.rollback" => "Gast auf Snapshot zurückgesetzt",
        "proxmox.delsnapshot" => "Snapshot gelöscht",
        "device.inventory" => "Inventar angefordert",
        "device.restart" => "Neustart ausgelöst",
        "device.shutdown" => "Herunterfahren ausgelöst",
        "device.restart.schedule" => "Neustart geplant",
        "device.restart.cancel" => "Geplanter Neustart abgebrochen",
        "device.restart.scheduled" => "Geplanter Neustart ausgeführt",
        "device.restart.missed" => "Geplanter Neustart verpasst",
        "device.wol" => "Wake-on-LAN gesendet",
        "device.message" => "Benachrichtigung gesendet",
        "device.type" => "Gerätetyp geändert",
        "device.timezone" => "Zeitzone geändert",
        "device.maintenance" => "Wartungsmodus geändert",
        "agent.update" => "Agent-Update angefordert",
        "agent.log" => "Agent-Log abgerufen",
        "customer.create" => "Kunde angelegt",
        "customer.update" => "Kunde geändert",
        "customer.delete" => "Kunde gelöscht",
        "customer.contact" => "Ansprechpartner beim Kunden geändert",
        "customer.link" => "Verknüpfung beim Kunden geändert",
        "customer.message" => "Nachricht an alle Geräte des Kunden",
        "site.create" => "Standort angelegt",
        "site.update" => "Standort geändert",
        "site.delete" => "Standort gelöscht",
        "site.token" => "Token erneuert",
        _ => action,
    };
}
