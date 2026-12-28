using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.Vmware;
using Bastion.Server.ServerRoles.Services;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.NetDevices;

/// <summary>Dialog „Netzwerkgerät hinzufügen“ und „bearbeiten“ (ab 0.66.0). js/network-device.js holt ihn dorthin, wo er gebraucht wird.</summary>
public sealed class FormModel(BastionDbContext db, UserAccess userAccess, NetworkDeviceService service, NetworkDeviceMonitor monitor, NetworkDeviceSecrets secrets) : PageModel
{
    public NetworkDeviceEntity Device { get; private set; } = Default();
    public DeviceSecrets Stored { get; private set; } = new();
    public IReadOnlyList<NetworkDeviceService.CustomerOption> Customers { get; private set; } = [];
    /// <summary>Der Haken „Ping“ ist gespeichert, es gibt also einen Ping-Check mit Messungen.</summary>
    public bool IsPinged => !IsNew && Device.Ping;
    public bool IsNew => Device.Id == Guid.Empty;

    /// <summary>Die Angaben des Dialogs für die API. Kennwörter und Schlüssel fehlen: Leer heißt beim Speichern „nicht ändern“.</summary>
    public NetworkDeviceInput State => new()
    {
        Customer = IsNew ? null : Device.CustomerId, Site = Device.SiteId, Monitor = Device.MonitorId == Guid.Empty ? null : Device.MonitorId, Name = Device.Name, Host = Device.Host, Kind = Device.Kind,
        WebPort = Device.WebPort, WebScheme = Device.WebScheme, Ping = Device.Ping, Snmp = Device.Snmp, Tr064 = Device.Tr064, SnmpVersion = Device.SnmpVersion, SnmpPort = Device.SnmpPort,
        SnmpUser = Device.SnmpUser, SnmpLevel = Device.SnmpLevel, SnmpAuth = Device.SnmpAuth, SnmpPrivacy = Device.SnmpPrivacy, SnmpWalkMax = Device.SnmpWalkMax, SnmpWalkVendor = Device.SnmpWalkVendor,
        Tr064User = Device.Tr064User, Ssh = Device.Ssh, SshPort = Device.SshPort, SshUser = Device.SshUser, SshLogin = Stored.SshKey is null ? "password" : "key", SshSystem = Device.SshSystem, SshOldMethods = Device.SshOldMethods,
        Rest = Device.Rest, RestPort = Device.RestPort, RestTls = Device.RestTls, RestUser = Device.RestUser, Vmware = Device.Vmware, VmwarePort = Device.VmwarePort, VmwareUser = Device.VmwareUser, AutoRefresh = Device.AutoRefresh, RefreshMinutes = Device.RefreshMinutes,
    };

    private static NetworkDeviceEntity Default() => new()
    {
        Kind = NetworkDeviceKinds.Other, WebPort = NetworkDeviceInput.DefaultWebPort, Ping = true, AutoRefresh = true, RefreshMinutes = NetworkDeviceInput.DefaultRefresh, SshPort = SshSteps.DefaultPort,
        SnmpVersion = SnmpOptions.V2, SnmpPort = SnmpOptions.DefaultPort, SnmpLevel = SnmpOptions.AuthPriv, SnmpAuth = SnmpOptions.AuthMethods[0], SnmpPrivacy = SnmpOptions.PrivacyMethods[0],
    };

    /// <summary>Darf der Benutzer Adresse und Zugangsdaten ändern (ab 0.107.0)? Bei einem neuen Gerät gehört das dazu.</summary>
    public bool CanLogin { get; private set; } = true;
    public bool CanDetails { get; private set; } = true;

    /// <summary>Gerät zum Ändern laden; ohne Id ein neues.</summary>
    private async Task<IActionResult?> LoadAsync(Guid? id, EffectiveAccess access, CancellationToken ct)
    {
        if (id is not { } known) return access.HasAny(Permissions.DevicesEditNetcreate) ? null : Forbid();
        var device = await db.NetworkDevices.FirstOrDefaultAsync(d => d.Id == known, ct);
        if (device is null || !access.Has(Permissions.DevicesViewNetdevices, device.CustomerId)) return NotFound();
        if (!access.Has(Permissions.DevicesEditNetdetails, device.CustomerId) && !access.Has(Permissions.DevicesEditNetlogin, device.CustomerId)) return Forbid();
        (CanLogin, CanDetails) = (access.Has(Permissions.DevicesEditNetlogin, device.CustomerId), access.Has(Permissions.DevicesEditNetdetails, device.CustomerId));
        Device = device;
        return null;
    }

    /// <summary>Ohne <paramref name="id"/> füllen die übrigen Angaben den Dialog vor, zum Beispiel aus dem Netzwerkscan.</summary>
    public async Task<IActionResult> OnGetAsync(Guid? id, Guid? customer, Guid? site, Guid? monitorId, string? name, string? host, string? kind, int? webPort, string? webScheme, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await LoadAsync(id, access, ct) is { } denied) return denied;
        Customers = await service.OptionsAsync(access, ct, IsNew ? Permissions.DevicesEditNetcreate : Permissions.Any.DevicesEdit);
        if (IsNew)
        {
            if (Customers.FirstOrDefault(c => c.Id == customer || c.Monitors.Any(m => m.Id == monitorId) || c.Sites.Any(x => x.Id == site)) is { } c) (Device.CustomerId, Device.MonitorId) = (c.Id, monitorId);
            else if (Customers.Count == 1) Device.CustomerId = Customers[0].Id;
            Device.SiteId = site;
            (Device.Name, Device.Host, Device.Kind) = (name ?? "", host ?? "", NetworkDeviceKinds.Find(kind).Key);
            (Device.WebPort, Device.WebScheme) = (webPort is > 0 and <= 65535 ? webPort.Value : NetworkDeviceInput.DefaultWebPort, webScheme is "http" or "https" ? webScheme : "auto");
        }
        else Stored = secrets.Read(Device);
        Response.Headers.CacheControl = "no-store";
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid? id, [FromForm] NetworkDeviceInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await LoadAsync(id, access, ct) is { } denied) return denied;
        var (fresh, snmp, host) = (IsNew, Device.Snmp, Device.Host);
        if (await service.SaveAsync(Device, input, access, ct) is { } error) return new JsonResult(new { ok = false, message = error });
        // Erste Abfrage gleich, damit die Geräteseite nicht leer bleibt. Dauert sie länger, holt die Seite das Ergebnis nach.
        var walk = Device.Snmp && (fresh || !snmp || host != Device.Host);
        var first = walk ? monitor.FirstReadAsync(Device, CancellationToken.None) : monitor.RefreshAsync(Device, CancellationToken.None);
        await Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(1), ct));
        return new JsonResult(new { ok = true, message = $"„{Device.Name}“ gespeichert.", id = Device.Id, href = $"/network-devices/{Device.Id}" });
    }

    public async Task<IActionResult> OnPostTestAsync(Guid? id, [FromForm] NetworkDeviceInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await LoadAsync(id, access, ct) is { } denied) return denied;
        // Der Test schickt gespeicherte Zugangsdaten an die Adresse aus dem Formular.
        if (!CanLogin) return Forbid();
        // Nur prüfen: Nichts davon darf in der Datenbank landen.
        db.Entry(Device).State = EntityState.Detached;
        var (r, ssh, rest, vmware, error) = await service.TestAsync(Device, input, access, ct);
        if (r is null) return new JsonResult(new { ok = false, message = error ?? "Das überwachende Gerät hat nichts zurückgemeldet." });
        var lines = new List<object>();
        if (r.Error is not null) lines.Add(new { ok = false, label = "Adresse", text = r.Error });
        else
        {
            if (input.Ping) lines.Add(new { ok = r.PingMs is not null, label = "Ping", text = r.PingMs is { } ms ? $"{NetworkDeviceFormat.Ms(ms)}{(r.Ip is null || r.Ip == Device.Host ? "" : $", {r.Ip}")}" : "Keine Antwort" });
            if (input.Snmp) lines.Add(new { ok = r.SnmpOk, label = "SNMP", text = r.SnmpOk ? r.System is { } s ? string.Join(", ", new[] { s.Name, r.Interfaces is { } i ? $"{i.Count} Schnittstellen" : null }.Where(x => !string.IsNullOrEmpty(x))) : "Antwortet" : r.SnmpError ?? "Keine Antwort" });
            if (input.Tr064) lines.Add(new { ok = r.Tr064Ok && r.Tr064?.Notice is null, label = "TR-064", text = r.Tr064Ok ? string.Join(", ", new[] { r.Tr064?.Model, r.Tr064?.Notice }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } t ? t : "Antwortet" : r.Tr064Error ?? "Keine Antwort" });
        }
        if (ssh is not null && r.Error is null) lines.Add(new
        {
            ok = ssh.Reading is not null, label = "SSH", text = ssh.Problem ?? string.Join(", ", new[] { ssh.Reading!.System.Name, ssh.Reading.Facts.Model, ssh.Reading.Facts.Version, ssh.Reading.Interfaces is { Count: > 0 } ports ? $"{ports.Count} Schnittstellen" : null }.Where(x => !string.IsNullOrEmpty(x))),
            // Den Schlüssel merkt sich der Dialog, gespeichert wird er erst mit dem Gerät.
            key = ssh.Answer.State == SshStates.Ok ? ssh.Answer.HostKey : null, other = ssh.Answer.State == SshStates.HostKey ? ssh.Answer.HostKey : null,
        });
        if (rest is not null && r.Error is null) lines.Add(new
        {
            ok = rest.Reading is not null, label = "REST", text = rest.Problem ?? string.Join(", ", new[] { rest.Reading!.System.Name, rest.Reading.Facts.Model, rest.Reading.Facts.Version, rest.Reading.Interfaces is { Count: > 0 } found ? $"{found.Count} Schnittstellen" : null }.Where(x => !string.IsNullOrEmpty(x))),
            certificate = rest.Answer.State == SshStates.Ok ? rest.Answer.HostKey : null, otherCertificate = rest.Answer.State == SshStates.HostKey ? rest.Answer.HostKey : null,
        });
        if (vmware is not null && r.Error is null)
        {
            var state = vmware.Reading?.Vmware;
            lines.Add(new
            {
                ok = state is not null, label = "Verbindung", text = vmware.Problem ?? string.Join(", ", new[] { InsightBuilder.Text(state!.Facts, "product"), InsightBuilder.Text(state.Facts, "version"), InsightBuilder.Text(state.Facts, "model") }.Where(x => x.Length > 0)),
                vmware = vmware.Answer.State == SshStates.Ok ? vmware.Answer.HostKey : null, otherVmware = vmware.Answer.State == SshStates.HostKey ? vmware.Answer.HostKey : null,
            });
            if (state is not null)
            {
                int Count(string table) => state.Tables.GetValueOrDefault(table)?.Count ?? 0;
                lines.Add(new { ok = true, label = "Ansehen", text = $"{Count("hosts")} {(Count("hosts") == 1 ? "Host" : "Hosts")} · {Count("vms")} {(Count("vms") == 1 ? "VM" : "VMs")} · {Count("stores")} Datenspeicher" });
                var may = state.Facts.GetValueOrDefault("canChange");
                // Ansehen reicht zum Speichern, deshalb ist das kein Fehler.
                lines.Add(new { ok = may is true, soft = may is not true, label = "Steuern", text = may is true ? "Starten, Stoppen und Snapshots gehen." : VmwareService.OnlyReading(state) });
            }
        }
        return new JsonResult(new { ok = true, lines });
    }
}
