using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.SignIn;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einen Anbieter einrichten (ab 0.113.0).</summary>
[RequirePermission(Permissions.SettingsSsoView, global: true, Change = Permissions.SettingsSso)]
public sealed class SsoProviderModel(BastionDbContext db, ProviderStore store, SignInWays ways, OidcClient oidc, SamlClient saml, LdapClient ldap, UserAccess access, AuditLog audit, TimeProvider time) : PageModel
{
    /// <summary>null = neu.</summary>
    public Guid? Id { get; private set; }
    public string Name { get; private set; } = "";
    public ProviderTemplate Template { get; private set; } = ProviderTemplate.Of(null);
    public ProviderConfig Config { get; private set; } = new();
    public bool HasSecret { get; private set; }
    public bool Full { get; private set; }
    public IReadOnlyList<RoleEntity> Roles { get; private set; } = [];
    public string Root => SignInEndpoints.Root(HttpContext);
    public string? Error { get; private set; }

    private async Task FillAsync(CancellationToken ct)
    {
        Full = (await access.GetAsync(ct)).IsFullAccess;
        Roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
    }

    public async Task<IActionResult> OnGetAsync(string id, string? template, CancellationToken ct)
    {
        await FillAsync(ct);
        if (Guid.TryParse(id, out var known))
        {
            if (store.Find(known) is not { } row) return Redirect("/settings/sso");
            (Id, Name, Template, Config) = (known, row.Name, ProviderTemplate.Of(row.Template), ProviderStore.Read(row));
            HasSecret = Config.Secret.Length > 0;
            return Page();
        }
        Template = ProviderTemplate.Of(template);
        Name = Template.Key is "oidc" or "ldap" or "saml" ? "" : Template.Name;
        Config = new() { Address = Template.Fixed ? Template.Address : "", Scopes = Template.Scopes, GroupClaim = Template.GroupClaim, UserFilter = LdapClient.DefaultFilter(Template.Key), Port = 636 };
        return Page();
    }

    private static string[] Lines(string? text, int max = 300) => [.. (text ?? "").Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => Validation.Clean(l, max)).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(200)];
    /// <summary>In einem DN stehen Kommas.</summary>
    private static string[] GroupLines(string? text) => [.. (text ?? "").Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => Validation.Clean(l, 300)).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(200)];

    public async Task<IActionResult> OnPostAsync(string id, string? template, string? name, string? address, string? clientId, string? secret, string? scopes, string? groupClaim, string? metadata, string? nameClaim, string? mailClaim,
        int? port, bool startTls, string? baseDn, string? bindDn, string? userFilter, string? certificate, string? tenants, string? domains, string? groups,
        bool create, string? roleMode, Guid? role, string[]? roleGroups, Guid?[]? groupRoles, bool trustTwoFactor, int? hours, CancellationToken ct)
    {
        await FillAsync(ct);
        LoginProviderEntity? row = null;
        if (Guid.TryParse(id, out var known) && (row = await db.LoginProviders.FirstOrDefaultAsync(p => p.Id == known, ct)) is null) return Redirect("/settings/sso");
        Id = row?.Id;
        Template = ProviderTemplate.Of(row?.Template ?? template);
        var kind = Template.Kind;
        var old = row is null ? new() : ProviderStore.Read(row);
        static string Text(string? value, int max) => Validation.Clean(value ?? "", max).Trim();
        address = Template.Fixed && Template.Key == "google" ? Template.Address : Text(address, 2000);
        // Zu einer anderen Adresse geht ein gespeichertes Geheimnis nie von selbst mit.
        var same = address.Equals(old.Address, StringComparison.OrdinalIgnoreCase);
        var next = new ProviderConfig
        {
            Address = address, ClientId = Text(clientId, 300), Secret = secret?.Trim() is { Length: > 0 } fresh ? store.Seal(fresh) : same ? old.Secret : "",
            Scopes = string.Join(' ', Text(scopes, 500).Split(' ', StringSplitOptions.RemoveEmptyEntries)), GroupClaim = Text(groupClaim, 200), Metadata = (metadata ?? "").Trim() is { Length: <= 200_000 } xml ? xml.Replace("\0", "") : "",
            NameClaim = Text(nameClaim, 200), MailClaim = Text(mailClaim, 200), Port = port ?? 0, StartTls = startTls, BaseDn = Text(baseDn, 500), BindDn = Text(bindDn, 500), UserFilter = Text(userFilter, 1000),
            Certificate = (certificate ?? "").Trim() is { Length: <= 50_000 } pem ? pem : "", Tenants = Lines(tenants), Domains = [.. Lines(domains).Select(d => d.TrimStart('@').ToLowerInvariant())], Groups = GroupLines(groups),
            Create = create, ByGroup = roleMode == "group", Role = role, TrustTwoFactor = trustTwoFactor, Hours = hours ?? 0,
            Roles = [.. (roleGroups ?? []).Zip(groupRoles ?? []).Where(p => !string.IsNullOrWhiteSpace(p.First) && p.Second is not null).Select(p => new GroupRole(Text(p.First, 300), p.Second!.Value)).Take(200)],
        };
        (Name, Config, HasSecret) = (Text(name, 60), next, next.Secret.Length > 0);
        var usedRoles = next.Roles.Select(r => r.Role).Append(next.Role ?? Guid.Empty).Where(r => r != Guid.Empty).ToHashSet();
        Error = !Full ? SsoModel.FullOnly : Name.Length == 0 ? "Bitte einen Namen eintragen, er steht auf dem Knopf der Anmeldeseite."
            : await db.LoginProviders.AnyAsync(p => p.Name == Name && p.Id != known, ct) ? "Diesen Namen gibt es schon."
            : usedRoles.Any(r => Roles.All(x => x.Id != r)) ? "Diese Rolle gibt es nicht mehr."
            // Sonst gälte dieselbe Kennung beim neuen Anbieter als derselbe Mensch.
            : row is not null && kind is ProviderKinds.OpenId or ProviderKinds.GitHub && !same && old.Address.Length > 0 && await db.LoginLinks.AnyAsync(l => l.ProviderId == known, ct) ? "Mit diesem Anbieter sind schon Benutzer verbunden, deshalb lässt sich seine Adresse nicht ändern. Leg für die neue Adresse einen eigenen Anbieter an."
            : row is not null && !same && old.Secret.Length > 0 && next.Secret.Length == 0 && kind != ProviderKinds.Saml ? "Die Adresse ist neu, bitte das Geheimnis noch einmal eintragen."
            : next.Problem(kind);
        if (Error is null)
            try
            {
                // Gleich ausprobieren, was ohne Anmeldung geht: So fällt ein Tippfehler hier auf und nicht erst auf der Anmeldeseite.
                if (kind == ProviderKinds.OpenId) await oidc.DiscoverAsync(next, ct);
                else if (kind == ProviderKinds.Saml) await saml.CheckAsync(next, ct);
                else if (kind == ProviderKinds.Ldap) await ldap.CheckAsync(next, ct);
            }
            catch (SignInException ex) { Error = ex.Message; }
        if (Error is not null) return Page();

        var changed = row is null || next.Connection != old.Connection;
        if (row is null) db.LoginProviders.Add(row = new() { Id = Guid.NewGuid(), Kind = kind, Template = Template.Key, CreatedUtc = time.GetUtcNow(), Order = store.All.Count });
        (row.Name, row.ConfigJson) = (Name, ProviderStore.Write(next));
        // Der letzte bewiesene Weg bleibt bewiesen, solange die Anmeldung mit Kennwort gesperrt ist: Sonst ließe sie sich danach nicht mehr verwalten.
        if (changed && !(ways.Current.Closed && !ways.Proved.Any(p => p.Id != row.Id))) row.ProvedUtc = null;
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(db, ct);
        await audit.WriteAsync("settings.sso", Name, (Id is null ? "angelegt" : "geändert") + $", {Template.Name}, neue Benutzer: {(next.Create ? "ja" : "nein")}" + (next.TrustTwoFactor ? ", 2FA beim Anbieter" : ""), ct);
        TempData["Message"] = Id is null ? "Gespeichert. Probier ihn mit „Testen“ aus und schalte ihn dann ein." : "Gespeichert.";
        return Redirect("/settings/sso");
    }
}
