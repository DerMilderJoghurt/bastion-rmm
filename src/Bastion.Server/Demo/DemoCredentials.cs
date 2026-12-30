using Bastion.Server.Credentials;
using Bastion.Server.Data;
using Bastion.Server.Remote;

namespace Bastion.Server.Demo;

/// <summary>Gespeicherte Zugänge der Demo (ab 0.113.0): am Kunden, am Standort und am Gerät, einer läuft bald ab.</summary>
internal static class DemoCredentials
{
    public static void Create(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var secrets = services.GetRequiredService<CredentialSecrets>();
        var (first, second) = (w.Machine("BS-SRV-01"), w.Machine("HAN-SRV-01"));
        CredentialEntity Add(string kind, string user, string name, double days, string? used = null)
        {
            var c = new CredentialEntity { Id = Guid.CreateVersion7(), Kind = kind, Port = ConnectModes.DefaultPort(kind), User = user, Name = name, CreatedUtc = w.Now.AddDays(-days), UpdatedUtc = w.Now.AddDays(-days), SecretUtc = w.Now.AddDays(-days), CreatedBy = DemoMode.UserName, UpdatedBy = DemoMode.UserName };
            secrets.Write(c, new(Password: "Demo-Kennwort"));
            if (used is not null) (c.LastUsedUtc, c.LastUsedBy, c.LastUsedOn) = (w.Now.AddHours(-days), DemoMode.UserName, used);
            db.Credentials.Add(c);
            return c;
        }
        var domain = Add(ConnectModes.Rdp, "rmm-admin", "Domänen-Administrator", 40, first.Name);
        (domain.CustomerId, domain.Domain, domain.Applies, domain.Confirm) = (w.CustomerOf(first).Id, DemoData.DomainOf(first.Site), CredentialRules.Domain, true);
        (domain.ExpiresOn, domain.RemindDays) = (DateOnly.FromDateTime(w.Now.DateTime).AddDays(9), 14);
        var local = Add(ConnectModes.Rdp, "Administrator", "Lokales Konto", 40);
        (local.CustomerId, local.Applies, local.Note) = (w.CustomerOf(first).Id, CredentialRules.Local, "Für Backup-Server und Hyper-V-Hosts");
        var ssh = Add(ConnectModes.Ssh, "admin", "Switch im Serverraum", 12);
        (ssh.CustomerId, ssh.Host, ssh.Note) = (w.CustomerOf(first).Id, "10.10.1.2", "Kein Agent, die Verbindung läuft über einen Server im selben Netz");
        Add(ConnectModes.Rdp, "wartung", "", 5, second.Name).AgentId = second.Id;
    }
}
