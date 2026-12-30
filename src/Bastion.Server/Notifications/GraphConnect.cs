using Bastion.Server.Data;
using Bastion.Server.Microsoft365;

namespace Bastion.Server.Notifications;

/// <summary>Richtet das Senden über Microsoft 365 per Anmeldung eines Administrators ein (ab 0.113.0), siehe <see cref="MicrosoftSetup"/>.</summary>
public sealed class GraphConnect(MicrosoftSetup setup, Notifier notifier)
{
    public const string AppName = "Bastion RMM";
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> _read = new();
    private static string Key(Guid user) => $"mail:{user:N}";

    /// <returns>Code, den der Administrator bei Microsoft eingibt, und die Adresse dafür.</returns>
    public async Task<(string Code, string Address, DateTimeOffset Until)> StartAsync(Guid user, bool read, CancellationToken ct)
    {
        _read[user] = read;
        return await setup.StartAsync(Key(user), role: false, ct);
    }

    public void Stop(Guid user) { setup.Stop(Key(user)); _read.TryRemove(user, out _); }

    /// <summary>Hat sich der Administrator schon angemeldet? Wenn ja, richtet Bastion alles ein und speichert es.</summary>
    /// <returns>null = noch nicht, sonst das Konto des Administrators.</returns>
    public async Task<string?> PollAsync(Guid user, BastionDbContext db, CancellationToken ct)
    {
        if (await setup.PollAsync(Key(user), ct) is not { } admin) return null;
        _read.TryRemove(user, out var read);
        var old = notifier.Settings;
        // Eine App, die Bastion hier schon angelegt hat, bleibt. Eine von Hand angelegte bleibt unberührt.
        var known = old.GraphObject.Length > 0 && admin.Tenant.Equals(old.GraphTenant, StringComparison.OrdinalIgnoreCase) ? old.GraphApp : null;
        MicrosoftSetup.Permission[] permissions = read ? [new(MicrosoftSetup.Graph, "Mail.Send"), new(MicrosoftSetup.Graph, "Mail.Read")] : [new(MicrosoftSetup.Graph, "Mail.Send")];
        await setup.SetUpAsync(admin, new(AppName, "Von Bastion RMM angelegt, sendet Benachrichtigungen.", permissions, known), app => notifier.SaveAsync(db, notifier.Settings with
        {
            GraphTenant = admin.Tenant, GraphApp = app.App, GraphSecret = notifier.Seal(Notifier.CertificateMark + app.Pfx), GraphObject = app.Service, GraphUntil = DateOnly.FromDateTime(app.Until.UtcDateTime),
        }, CancellationToken.None));
        return admin.Account;
    }

    internal static string Problem(string error, string text) => MicrosoftSetup.Problem(error, text);

    /// <summary>Exchange-Befehle, mit denen die App nur noch dieses eine Postfach benutzen darf.</summary>
    public static string Limit(string app, string service, string from)
    {
        static string Quote(string v) => v.Replace("'", "''", StringComparison.Ordinal);
        var id = service.Length > 0 ? service : "OBJEKT-ID-DER-UNTERNEHMENSANWENDUNG";
        return $"""
            Install-Module ExchangeOnlineManagement -Scope CurrentUser
            Connect-ExchangeOnline
            New-ServicePrincipal -AppId '{Quote(app)}' -ObjectId '{Quote(id)}' -DisplayName '{AppName}'
            New-ManagementScope -Name '{AppName} Absender' -RecipientRestrictionFilter "EmailAddresses -eq '{Quote(from)}'"
            New-ManagementRoleAssignment -App '{Quote(app)}' -Role 'Application Mail.Send' -CustomResourceScope '{AppName} Absender'
            Test-ServicePrincipalAuthorization -Identity '{Quote(app)}' -Resource '{Quote(from)}'
            """;
    }
}
