using System.Security.Cryptography;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <param name="Manage">Der neue Benutzer darf auch ändern, sonst nur lesen.</param>
/// <param name="Harden">Telnet, FTP, die Weboberfläche ohne Verschlüsselung und die alte API ausschalten.</param>
/// <param name="NewName">So heißt der Router danach. Leer = bleibt.</param>
public sealed record AdoptInput(string Host, string User, string? Password, int? Port, Guid Customer, Guid? Site, Guid Monitor, string Name, string? NewName, bool Manage, bool Harden);

/// <summary>Richtet am Router einen eigenen Benutzer für Bastion ein und nimmt ihn auf (ab 0.83.0). Für fabrikneue und für vorhandene Geräte.</summary>
public sealed class RosAdopt(BastionDbContext db, RosClient routers, NetworkDeviceSecrets secrets, NetworkDeviceService service, NetworkDeviceMonitor monitor)
{
    public const string Account = "bastion";
    // Gemessen an 6.49 und 7.25: Ohne diese Rechte fehlen Bereiche oder Befehle. Was nicht genannt ist, ließe der Router bei einer vorhandenen Gruppe stehen.
    private const string Look = "ssh,read,test,api,!write,!policy,!ftp,!reboot,!sensitive,!sniff", Change = "ssh,read,test,api,write,policy,ftp,reboot,sensitive,sniff";

    public static string NewPassword() => RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 28);

    /// <summary>Befehle für den Benutzer und REST mit eigenem Zertifikat. Sie lassen sich beliebig oft ausführen.</summary>
    /// <remarks>RouterOS 6 kennt das Recht „rest-api“ nicht und hat kein REST.</remarks>
    public static string Commands(string password, bool manage, bool harden, string? name = null)
    {
        var rights = manage ? Change : Look;
        var lines = new List<string>
        {
            $":local rights \"{rights}\"",
            ":local seven ([:pick [/system resource get version] 0 1] = \"7\")",
            ":if ($seven) do={:set rights ($rights . \",rest-api\")}",
            $":if ([:len [/user group find name=\"{Account}\"]] = 0) do={{/user group add name={Account} policy=$rights}} else={{/user group set [find name=\"{Account}\"] policy=$rights}}",
            $":if ([:len [/user find name=\"{Account}\"]] = 0) do={{/user add name={Account} group={Account} password={Ros.Quote(password)} comment=\"Bastion RMM\"}} else={{/user set [find name=\"{Account}\"] group={Account} password={Ros.Quote(password)} disabled=no}}",
            "/ip service set ssh disabled=no",
            // Ein vorhandenes Zertifikat bleibt, daran hängt vielleicht noch etwas anderes.
            $":if ($seven) do={{:if ([/ip service get [find name=\"www-ssl\" !dynamic] certificate] = \"none\") do={{:if ([:len [/certificate find name=\"{Account}\"]] = 0) do={{/certificate add name={Account} common-name={Account} days-valid=3650 key-size=2048 key-usage=digital-signature,key-encipherment,tls-server; /certificate sign {Account}; :delay 3s}}; /ip service set www-ssl certificate={Account}}}; /ip service set www-ssl disabled=no}}",
        };
        if (harden) lines.Add("/ip service set telnet disabled=yes; /ip service set ftp disabled=yes; /ip service set www disabled=yes; /ip service set api disabled=yes");
        if (!string.IsNullOrWhiteSpace(name)) lines.Add($"/system identity set name={Ros.Quote(name.Trim())}");
        return string.Join('\n', lines);
    }

    /// <returns>Das neue Gerät oder ein Fehlertext.</returns>
    public async Task<(NetworkDeviceEntity? Device, string? Problem)> RunAsync(AdoptInput input, EffectiveAccess access, string user, CancellationToken ct)
    {
        if (NetworkDeviceInput.NormalizeHost(input.Host) is not { } host) return (null, "Bitte eine IPv4-Adresse oder einen Hostnamen angeben, ohne http:// und ohne Port.");
        if (string.IsNullOrWhiteSpace(input.User)) return (null, "Bitte den bisherigen Benutzer angeben, meist „admin“.");
        // Ein zweites Mal bekäme der Benutzer ein neues Kennwort, und das vorhandene Gerät käme nicht mehr hinein.
        var port = input.Port ?? SshSteps.DefaultPort;
        if (await db.NetworkDevices.Where(d => d.CustomerId == input.Customer && d.Host == host && (!d.Ssh || d.SshPort == port)).Select(d => d.Name).FirstOrDefaultAsync(ct) is { } there) return (null, $"Unter dieser Adresse gibt es bei diesem Kunden schon „{there}“. Trage dort SSH oder REST ein.");
        // Rechte prüfen, bevor am Router etwas passiert.
        var password = NewPassword();
        var target = new NetworkDeviceEntity { Id = Guid.NewGuid(), Name = input.Name, Host = host, CustomerId = input.Customer, MonitorId = input.Monitor, Ssh = true, SshPort = port, SshUser = input.User.Trim(), SshOldMethods = true };
        secrets.Write(target, new(SshPassword: input.Password ?? ""));
        var plan = new NetworkDeviceInput
        {
            Customer = input.Customer, Site = input.Site, Monitor = input.Monitor, Name = input.Name, Host = host, Kind = "router", WebPort = NetworkDeviceInput.DefaultWebPort, WebScheme = "auto", Ping = true, AutoRefresh = true, RefreshMinutes = NetworkDeviceInput.DefaultRefresh, SnmpWalkMax = 5000,
            Ssh = true, SshPort = target.SshPort, SshUser = Account, SshLogin = "password", SshPassword = password, SshSystem = RouterOsSystem.Id, SshOldMethods = true,
        };
        if (await service.CheckAsync(plan, access, ct) is { } denied) return (null, denied);

        var look = await routers.RunAsync(target, [RosCatalog.Singles["resource"]], ct, user);
        if (look.Problem is not null) return (null, look.Problem);
        if (look.Results is not [{ Rows: [var resource, ..] }] || Ros.Version(resource.Get("version")) is not { } version) return (null, "Dort antwortet kein RouterOS, oder dem Benutzer fehlt das Recht zum Lesen.");
        // Ab hier läuft es zu Ende: Ein halb eingerichteter Router nützt niemandem.
        if (await routers.DoAsync(target, new(RosPlans.Script(Commands(password, input.Manage, input.Harden, input.NewName)), 60, Lines: true), CancellationToken.None, user) is { } failed) return (null, $"Der Router hat die Einrichtung abgelehnt: {failed}");
        plan.SshOldMethods = version.Major < 7;
        if (version.Major >= 7) (plan.Rest, plan.RestPort, plan.RestTls, plan.RestUser, plan.RestPassword) = (true, 443, true, Account, password);
        var device = new NetworkDeviceEntity();
        if (await service.SaveAsync(device, plan, access, CancellationToken.None) is { } problem) return (null, problem);
        await monitor.RefreshAsync(device, CancellationToken.None);
        return (device, null);
    }
}
