using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.SignIn;

/// <summary>Vorlage für einen Anbieter. Sie füllt nur das Formular vor.</summary>
/// <param name="Kind">oidc, github, saml oder ldap</param>
/// <param name="Address">Beispiel, bei Google und GitHub gilt es für alle.</param>
public sealed record ProviderTemplate(string Key, string Name, string Kind, string Address, bool Fixed = false)
{
    public string Hint { get; init; } = "";
    public string Scopes { get; init; } = "openid profile email";
    public string GroupClaim { get; init; } = "groups";

    public static readonly IReadOnlyList<ProviderTemplate> All =
    [
        new("entra", "Microsoft Entra ID", ProviderKinds.OpenId, "https://login.microsoftonline.com/VERZEICHNIS-ID/v2.0") { Hint = "Im Entra Admin Center eine App-Registrierung anlegen, Plattform „Web“, mit der Umleitungsadresse von unten. Für Rollen nach Gruppe unter „Tokenkonfiguration“ den Gruppenanspruch hinzufügen: Entra nennt Gruppen mit ihrer Objekt-ID, nicht mit dem Namen." },
        new("google", "Google", ProviderKinds.OpenId, "https://accounts.google.com", true) { Hint = "In der Google Cloud Console unter „APIs & Dienste“ eine OAuth-Client-ID vom Typ „Webanwendung“ anlegen. Google schickt keine Gruppen, die Rolle ist deshalb fest." },
        new("authentik", "Authentik", ProviderKinds.OpenId, "https://auth.example.de/application/o/bastion/") { Hint = "Einen „OAuth2/OpenID Provider“ mit einer Anwendung anlegen. Die Gruppen stehen dort schon im Bereich „profile“." },
        new("keycloak", "Keycloak", ProviderKinds.OpenId, "https://sso.example.de/realms/REALM") { Hint = "Einen Client mit „Client authentication“ anlegen. Für Gruppen einen Mapper „Group Membership“ mit dem Namen „groups“ hinzufügen und dort „Full group path“ ausschalten." },
        new("authelia", "Authelia", ProviderKinds.OpenId, "https://auth.example.de") { Scopes = "openid profile email groups", Hint = "Den Client in der Konfiguration von Authelia unter „identity_providers, oidc, clients“ eintragen." },
        new("okta", "Okta", ProviderKinds.OpenId, "https://FIRMA.okta.com") { Scopes = "openid profile email groups", Hint = "Eine App-Integration „OIDC, Web Application“ anlegen und dort einen Gruppenanspruch „groups“ einrichten." },
        new("oidc", "Anderer Anbieter mit OpenID Connect", ProviderKinds.OpenId, "https://sso.example.de"),
        new("github", "GitHub", ProviderKinds.GitHub, "https://github.com", true) { Scopes = "read:user user:email read:org", Hint = "Unter „Developer settings“ eine OAuth App anlegen. Als Gruppe gilt der Name einer Organisation, oder „organisation/team“." },
        new("saml", "SAML 2.0", ProviderKinds.Saml, "") { Hint = "Bastion beim Anbieter mit den Adressen von unten eintragen. Er muss seine Antwort oder die Assertion darin signieren." },
        new("ad", "Active Directory", ProviderKinds.Ldap, "dc01.example.local") { GroupClaim = "", Hint = "Bastion sucht den Benutzer mit einem eigenen Konto, das nur lesen darf, und prüft sein Kennwort dann beim Domänencontroller." },
        new("ldap", "Anderer LDAP-Server", ProviderKinds.Ldap, "ldap.example.de") { GroupClaim = "", Hint = "Zum Beispiel OpenLDAP, LLDAP, FreeIPA oder der LDAP-Zugang von Authentik." },
    ];

    public static ProviderTemplate Of(string? key) => All.FirstOrDefault(t => t.Key == key) ?? All.First(t => t.Key == "oidc");
}

public static class ProviderKinds
{
    public const string OpenId = "oidc", GitHub = "github", Saml = "saml", Ldap = "ldap";
    public static string Label(string kind) => kind switch { OpenId => "OpenID Connect", GitHub => "OAuth", Saml => "SAML 2.0", Ldap => "LDAP", _ => kind };
}

/// <summary>Wer in dieser Gruppe ist, bekommt diese Rolle. Die erste passende Zeile zählt.</summary>
public sealed record GroupRole(string Group, Guid Role);

/// <summary>Einstellungen eines Anbieters, so wie sie in der Datenbank stehen. Das Geheimnis steht nur verschlüsselt darin.</summary>
public sealed record ProviderConfig
{
    /// <summary>OpenID: Aussteller, GitHub: Adresse, SAML: Adresse der Metadaten, LDAP: Name des Servers.</summary>
    public string Address { get; init; } = "";
    public string ClientId { get; init; } = "";
    /// <summary>Clientschlüssel oder Kennwort des Suchkontos, verschlüsselt.</summary>
    public string Secret { get; init; } = "";
    public string Scopes { get; init; } = "openid profile email";
    /// <summary>In diesem Feld nennt der Anbieter die Gruppen.</summary>
    public string GroupClaim { get; init; } = "groups";

    /// <summary>SAML: eingefügte Metadaten, wenn der Anbieter keine Adresse dafür hat.</summary>
    public string Metadata { get; init; } = "";
    /// <summary>SAML: Felder für Benutzername und E-Mail, leer = üblich benannte und die Kennung selbst.</summary>
    public string NameClaim { get; init; } = "";
    public string MailClaim { get; init; } = "";

    public int Port { get; init; } = 636;
    /// <summary>LDAP: erst nach dem Verbinden verschlüsseln. Unverschlüsselt gibt es nicht.</summary>
    public bool StartTls { get; init; }
    public string BaseDn { get; init; } = "";
    public string BindDn { get; init; } = "";
    public string UserFilter { get; init; } = "";
    /// <summary>LDAP: Zertifikat der eigenen Zertifizierungsstelle (PEM), leer = nur öffentlich anerkannte.</summary>
    public string Certificate { get; init; } = "";

    /// <summary>Nur aus diesen Verzeichnissen (Entra ID).</summary>
    public IReadOnlyList<string> Tenants { get; init; } = [];
    public IReadOnlyList<string> Domains { get; init; } = [];
    /// <summary>Nur, wer in einer dieser Gruppen ist.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>Konto beim ersten Anmelden selbst anlegen.</summary>
    public bool Create { get; init; }
    public bool ByGroup { get; init; }
    public Guid? Role { get; init; }
    public IReadOnlyList<GroupRole> Roles { get; init; } = [];

    /// <summary>Der Anbieter prüft den zweiten Faktor, Bastion fragt nicht noch einmal.</summary>
    public bool TrustTwoFactor { get; init; }
    /// <summary>Nach so vielen Stunden muss man sich beim Anbieter neu anmelden, 0 = wie bei allen.</summary>
    public int Hours { get; init; } = 12;

    /// <summary>Alles, woran sich entscheidet, wem Bastion glaubt. Ändert sich das, gilt eine frühere erfolgreiche Anmeldung nicht mehr als Beweis.</summary>
    [JsonIgnore] public string Connection => JsonSerializer.Serialize(new object[] { Address, ClientId, Secret, Scopes, Metadata, Port, StartTls, BaseDn, BindDn, UserFilter, Certificate, Tenants, Domains, Groups });

    internal static readonly string[] SharedTenants = ["common", "organizations", "consumers"];
    internal static bool IsEntra(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Host.Equals("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase);
    internal static bool IsGoogle(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase);
    /// <summary>Entra ID für mehrere Verzeichnisse.</summary>
    [JsonIgnore] public bool ManyTenants => IsEntra(Address) && SharedTenants.Contains(new Uri(Address).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "common", StringComparer.OrdinalIgnoreCase);

    /// <summary>Sicher genug: https, oder dieser Rechner selbst.</summary>
    internal static Uri? Web(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp && u.IsLoopback) && u.UserInfo.Length == 0 ? u : null;

    public string? Problem(string kind)
    {
        switch (kind)
        {
            case ProviderKinds.OpenId or ProviderKinds.GitHub:
                if (Web(Address) is null) return "Bitte eine Adresse mit https:// eintragen.";
                if (Address.Contains("VERZEICHNIS-ID", StringComparison.Ordinal) || Address.Contains("/REALM", StringComparison.Ordinal) || Address.Contains("//FIRMA.", StringComparison.Ordinal)) return "In der Adresse steht noch der Platzhalter der Vorlage.";
                if (ClientId.Length == 0 || Secret.Length == 0) return "Bitte Client-ID und Clientschlüssel eintragen.";
                if (kind == ProviderKinds.OpenId && !Scopes.Split(' ').Contains("openid")) return "Unter „Bereiche“ muss „openid“ stehen.";
                break;
            case ProviderKinds.Saml:
                if (Metadata.Length == 0 && Web(Address) is null) return "Bitte die Adresse der Metadaten mit https:// eintragen oder die Metadaten einfügen.";
                break;
            case ProviderKinds.Ldap:
                if (Uri.CheckHostName(Address) == UriHostNameType.Unknown || Port is < 1 or > 65535) return "Bitte Server und Port prüfen.";
                if (BaseDn.Length == 0 || BindDn.Length == 0 || Secret.Length == 0) return "Bitte Suchbasis, Suchkonto und sein Kennwort eintragen. Ohne Suchkonto findet Bastion niemanden.";
                if (!UserFilter.Contains("{0}", StringComparison.Ordinal)) return "Im Filter muss {0} stehen, dort setzt Bastion den eingegebenen Namen ein.";
                if (Certificate.Length > 0) try { using var _ = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(Certificate); } catch (CryptographicException) { return "Das Zertifikat ist nicht lesbar. Es muss mit „-----BEGIN CERTIFICATE-----“ anfangen."; }
                break;
            default: return "Diese Art gibt es nicht.";
        }
        if (Hours is < 0 or > 720) return "Die Dauer liegt zwischen 0 und 720 Stunden.";
        if (Tenants.Any(t => !Guid.TryParse(t, out _))) return "Verzeichnisse bitte mit ihrer ID eintragen, zum Beispiel 00000000-0000-0000-0000-000000000000.";
        if (Domains.Any(d => !d.Contains('.') || Uri.CheckHostName(d) != UriHostNameType.Dns)) return "Domänen bitte ohne @ eintragen, zum Beispiel example.de.";
        if (ManyTenants && Tenants.Count == 0) return "Diese Adresse lässt Konten aus jedem Verzeichnis bei Microsoft zu. Trag die erlaubten Verzeichnisse ein oder nimm die Adresse mit deiner Verzeichnis-ID.";
        if (!Create) return null;
        // Dort legt sich jeder selbst ein Konto an.
        if (kind == ProviderKinds.OpenId && IsGoogle(Address) && Domains.Count == 0) return "Bei Google kann sich jeder ein Konto anlegen. Trag zuerst die Domäne deiner Firma ein.";
        if (kind == ProviderKinds.GitHub && Groups.Count == 0 && !ByGroup) return "Bei GitHub kann sich jeder ein Konto anlegen. Trag zuerst deine Organisation ein.";
        if (ByGroup ? Roles.Count == 0 : Role is null) return "Bitte wählen, welche Rolle neue Konten bekommen.";
        return null;
    }
}

/// <summary>Was ein Anbieter über jemanden sagt, der sich dort gerade angemeldet hat.</summary>
/// <param name="Subject">Bleibt immer gleich, daran erkennt Bastion das Konto wieder.</param>
/// <param name="Mail">Nur, wenn der Anbieter dafür bürgt.</param>
public sealed record ExternalIdentity(string Subject, string UserName, string Mail, string Name, IReadOnlyList<string> Groups)
{
    public string Tenant { get; init; } = "";
    /// <summary>Domäne, für die der Anbieter bürgt; leer = keine.</summary>
    public string Domain { get; init; } = "";
    public string? Note { get; init; }
    public bool In(string group) => Groups.Contains(group, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Text für die Anmeldeseite. Einzelheiten stehen nur im Log.</summary>
public sealed class SignInException(string text, Exception? inner = null) : Exception(text, inner);

/// <summary>Die eingerichteten Anbieter (ab 0.113.0).</summary>
public sealed class ProviderStore(IDataProtectionProvider protection)
{
    private IDataProtector Protector => protection.CreateProtector("Bastion.SignIn.v1");
    private volatile IReadOnlyList<LoginProviderEntity> _all = [];

    public IReadOnlyList<LoginProviderEntity> All => _all;
    public IEnumerable<LoginProviderEntity> Active => _all.Where(p => p.Enabled);
    public LoginProviderEntity? Find(Guid id) => _all.FirstOrDefault(p => p.Id == id);

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _all = await db.LoginProviders.AsNoTracking().OrderBy(p => p.Order).ThenBy(p => p.Name).ToListAsync(ct);

    public static ProviderConfig Read(LoginProviderEntity p) { try { return JsonSerializer.Deserialize<ProviderConfig>(p.ConfigJson, JsonSerializerOptions.Web) ?? new(); } catch (JsonException) { return new(); } }
    public static string Write(ProviderConfig c) => JsonSerializer.Serialize(c, JsonSerializerOptions.Web);

    public string Seal(string secret) => secret.Length == 0 ? "" : Protector.Protect(secret);
    public string Open(ProviderConfig c)
    {
        try { return c.Secret.Length == 0 ? "" : Protector.Unprotect(c.Secret); }
        catch (CryptographicException ex) { throw new SignInException("Das gespeicherte Geheimnis dieses Anbieters ist nicht mehr lesbar. Ein Administrator muss es neu eintragen.", ex); }
    }
}
