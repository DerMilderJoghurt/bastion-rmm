using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Security.Cryptography.X509Certificates;
using System.ServiceModel.Security;
using System.Xml.Linq;
using Bastion.Server.Data;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using ITfoxtec.Identity.Saml2.Schemas.Metadata;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace Bastion.Server.SignIn;

/// <summary>SAML 2.0 als „Service Provider“ (ab 0.113.0). Signaturen prüft ITfoxtec.Identity.Saml2. Nur Anmeldungen, die in Bastion begonnen haben.</summary>
public sealed class SamlClient(IHttpClientFactory http, TimeProvider time)
{
    private static readonly XNamespace Md = "urn:oasis:names:tc:SAML:2.0:metadata";
    private sealed record Partner(string EntityId, Uri SignOn, IReadOnlyList<X509Certificate2> Certificates, DateTimeOffset At);
    private readonly ConcurrentDictionary<string, Partner> _known = new();
    private static readonly TimeSpan Keep = TimeSpan.FromHours(12);

    /// <summary>Unter diesem Namen und dieser Adresse kennt der Anbieter Bastion.</summary>
    public static string EntityId(string root, Guid provider) => $"{root}/login/saml/{provider}/metadata";
    public static string Consumer(string root, Guid provider) => $"{root}/login/saml/{provider}";

    public static string Describe(string root, Guid provider) => new XDocument(new XElement(Md + "EntityDescriptor", new XAttribute("entityID", EntityId(root, provider)),
        new XElement(Md + "SPSSODescriptor", new XAttribute("protocolSupportEnumeration", "urn:oasis:names:tc:SAML:2.0:protocol"), new XAttribute("AuthnRequestsSigned", "false"), new XAttribute("WantAssertionsSigned", "true"),
            new XElement(Md + "NameIDFormat", "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent"),
            new XElement(Md + "AssertionConsumerService", new XAttribute("Binding", "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST"), new XAttribute("Location", Consumer(root, provider)), new XAttribute("index", "0"), new XAttribute("isDefault", "true"))))).ToString();

    private async Task<Partner> PartnerAsync(ProviderConfig c, bool fresh, CancellationToken ct)
    {
        var key = c.Metadata.Length > 0 ? c.Metadata : c.Address;
        if (!fresh && _known.TryGetValue(key, out var known) && time.GetUtcNow() - known.At < Keep) return known;
        try
        {
            var xml = c.Metadata.Length > 0 ? c.Metadata : await http.CreateClient(OidcClient.HttpClientName).GetStringAsync(c.Address, ct);
            var found = new EntityDescriptor().ReadIdPSsoDescriptor(xml);
            var signOn = found.IdPSsoDescriptor?.SingleSignOnServices?.FirstOrDefault(s => s.Binding.OriginalString == "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect")?.Location ?? throw new SignInException("In den Metadaten fehlt die Adresse zum Anmelden (HTTP-Redirect).");
            var keys = found.IdPSsoDescriptor.SigningCertificates?.ToList() ?? [];
            if (keys.Count == 0) throw new SignInException("In den Metadaten fehlt das Zertifikat, mit dem der Anbieter signiert.");
            return _known[key] = new(found.EntityId, signOn, keys, time.GetUtcNow());
        }
        catch (Exception ex) when (ex is not (SignInException or OperationCanceledException)) { throw new SignInException("Die Metadaten des Anbieters sind nicht lesbar.", ex); }
    }

    public Task CheckAsync(ProviderConfig c, CancellationToken ct) => PartnerAsync(c, true, ct);

    private static Saml2Configuration Rules(Partner idp, string root, Guid provider)
    {
        var rules = new Saml2Configuration
        {
            Issuer = EntityId(root, provider), AllowedIssuer = idp.EntityId, SingleSignOnDestination = idp.SignOn, AudienceRestricted = true,
            // Welches Zertifikat gilt, steht in den Metadaten. Es ist fast immer selbst ausgestellt.
            CertificateValidationMode = X509CertificateValidationMode.None, RevocationMode = X509RevocationMode.NoCheck,
        };
        rules.AllowedAudienceUris.Add(rules.Issuer);
        rules.SignatureValidationCertificates.AddRange(idp.Certificates);
        return rules;
    }

    public static string NewRequest() => "_" + Guid.NewGuid().ToString("N");

    public async Task<string> StartAsync(LoginProviderEntity p, string root, string state, PendingSignIn pending, CancellationToken ct)
    {
        var rules = Rules(await PartnerAsync(ProviderStore.Read(p), false, ct), root, p.Id);
        var binding = new Saml2RedirectBinding { RelayState = state };
        binding.Bind(new Saml2AuthnRequest(rules) { Id = new Saml2Id(pending.Request), AssertionConsumerServiceUrl = new Uri(pending.Callback), ForceAuthn = pending.Mode == "login" ? null : true });
        return binding.RedirectLocation.OriginalString;
    }

    public async Task<ExternalIdentity> FinishAsync(LoginProviderEntity p, string root, PendingSignIn pending, NameValueCollection form, CancellationToken ct)
    {
        var c = ProviderStore.Read(p);
        try { return Read(c, await PartnerAsync(c, false, ct), root, p.Id, pending, form); }
        // Der Anbieter kann sein Zertifikat gerade gewechselt haben.
        catch (SignInException ex) when (ex.InnerException is not null && c.Metadata.Length == 0) { return Read(c, await PartnerAsync(c, true, ct), root, p.Id, pending, form); }
    }

    private ExternalIdentity Read(ProviderConfig c, Partner idp, string root, Guid provider, PendingSignIn pending, NameValueCollection form)
    {
        var rules = Rules(idp, root, provider);
        var binding = new Saml2PostBinding();
        var response = new Saml2AuthnResponse(rules);
        var request = new ITfoxtec.Identity.Saml2.Http.HttpRequest { Method = "POST", Form = form, Binding = binding };
        try
        {
            binding.ReadSamlResponse(request, response);
            if (response.Status != Saml2StatusCodes.Success) throw new SignInException($"Der Anbieter hat die Anmeldung abgelehnt ({response.Status}).");
            binding.Unbind(request, response);
        }
        catch (Exception ex) when (ex is not SignInException) { throw new SignInException("Die Antwort des Anbieters ist nicht gültig oder nicht richtig signiert.", ex); }
        if (response.InResponseToAsString != pending.Request) throw new SignInException("Die Antwort gehört nicht zu dieser Anmeldung.");
        // Die äußere Antwort muss nicht signiert sein. Deshalb zählt, was in der signierten Assertion selbst steht.
        var assertion = response.Saml2SecurityToken?.Assertion ?? throw new SignInException("In der Antwort fehlt die Assertion.");
        var now = time.GetUtcNow().UtcDateTime;
        if (!assertion.Subject.SubjectConfirmations.Any(s => s.Method == Microsoft.IdentityModel.Tokens.Saml2.Saml2Constants.ConfirmationMethods.Bearer && s.SubjectConfirmationData is { } d
            && d.InResponseTo?.Value == pending.Request && d.Recipient?.OriginalString == pending.Callback && d.NotOnOrAfter > now.AddMinutes(-2)))
            throw new SignInException("Die Assertion gehört nicht zu dieser Anmeldung.");

        var id = assertion.Subject.NameId;
        if (id is null || string.IsNullOrWhiteSpace(id.Value)) throw new SignInException("In der Antwort fehlt die Kennung des Benutzers (NameID).");
        if (id.Format?.OriginalString.EndsWith(":transient", StringComparison.Ordinal) == true) throw new SignInException("Der Anbieter schickt eine Kennung, die sich jedes Mal ändert (transient). Stell sie dort auf „persistent“ oder die E-Mail-Adresse.");
        var fields = assertion.Statements.OfType<Saml2AttributeStatement>().SelectMany(s => s.Attributes).GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.SelectMany(a => a.Values).Where(v => !string.IsNullOrWhiteSpace(v)).ToList(), StringComparer.OrdinalIgnoreCase);
        string One(params string[] names) => names.Where(n => n.Length > 0).Select(n => fields.GetValueOrDefault(n)?.FirstOrDefault()).FirstOrDefault(v => v is not null)?.Trim() ?? "";
        const string soap = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/";
        var mail = One(c.MailClaim, "email", "mail", soap + "emailaddress", "urn:oid:0.9.2342.19200300.100.1.3");
        if (mail.Length == 0 && id.Value.Contains('@')) mail = id.Value;
        if (!System.Net.Mail.MailAddress.TryCreate(mail, out _)) mail = "";
        var name = One(c.NameClaim, "username", "uid", "preferred_username", "http://schemas.goauthentik.io/2021/02/saml/username", soap + "name", "urn:oid:0.9.2342.19200300.100.1.1");
        var full = One("displayName", "name", "http://schemas.microsoft.com/identity/claims/displayname", "urn:oid:2.16.840.1.113730.3.1.241");
        var groups = c.GroupClaim.Length > 0 && fields.TryGetValue(c.GroupClaim, out var own) ? own : new[] { "groups", "memberOf", "http://schemas.microsoft.com/ws/2008/06/identity/claims/groups", "http://schemas.xmlsoap.org/claims/Group" }.Select(n => fields.GetValueOrDefault(n)).FirstOrDefault(v => v is not null) ?? [];
        // Der Anbieter gehört zur eigenen Firma und bürgt für seine Angaben.
        return new(id.Value.Trim(), name.Length > 0 ? name : id.Value.Trim(), mail, full, groups) { Domain = OidcClient.DomainOf(mail), Tenant = One("http://schemas.microsoft.com/identity/claims/tenantid") };
    }
}
