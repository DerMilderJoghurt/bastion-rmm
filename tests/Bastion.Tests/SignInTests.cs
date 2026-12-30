using System.Collections.Specialized;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml;
using Bastion.Server.Data;
using Bastion.Server.SignIn;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace Bastion.Tests;

/// <summary>Single Sign-on, ab 0.113.0.</summary>
public sealed class SignInTests
{
    private const string Issuer = "https://sso.example.de/realms/firma";
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "a" };
    private static readonly Guid Role = Guid.NewGuid();
    private static readonly ProviderConfig Open = new() { Address = Issuer, ClientId = "bastion", Secret = "x" };

    private static OpenIdConnectConfiguration Found(string issuer = Issuer) { var c = new OpenIdConnectConfiguration { Issuer = issuer }; c.SigningKeys.Add(Key); return c; }

    private static string Token(Action<SecurityTokenDescriptor>? change = null, SigningCredentials? by = null)
    {
        var d = new SecurityTokenDescriptor
        {
            Issuer = Issuer, Audience = "bastion", Expires = DateTime.UtcNow.AddMinutes(5), SigningCredentials = by ?? new(Key, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object> { ["sub"] = "42", ["nonce"] = "n", ["preferred_username"] = "anna", ["email"] = "anna@example.de", ["email_verified"] = true, ["groups"] = new[] { "it" } },
        };
        change?.Invoke(d);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(d);
    }

    private static Task<Dictionary<string, JsonElement>> Validate(string token, ProviderConfig? c = null, string issuer = Issuer) => OidcClient.ValidateAsync(token, c ?? Open, Found(issuer), "n", CancellationToken.None);

    [Fact]
    public async Task Ein_richtiges_ID_Token_ergibt_den_Benutzer()
    {
        var who = OidcClient.Identity(Open, await Validate(Token()));
        Assert.Equal(("42", "anna", "anna@example.de", "example.de"), (who.Subject, who.UserName, who.Mail, who.Domain));
        Assert.True(who.In("IT"));
    }

    [Fact]
    public async Task Falsche_ID_Token_gelten_nicht()
    {
        Task Bad(string token) => Assert.ThrowsAsync<SignInException>(() => Validate(token));
        await Bad(Token(d => d.Issuer = "https://fremd.example"));
        await Bad(Token(d => d.Audience = "andere"));
        await Bad(Token(d => d.Expires = DateTime.UtcNow.AddMinutes(-10)));
        await Bad(Token(d => d.Expires = null));
        await Bad(Token(d => d.Claims["nonce"] = "m"));
        await Bad(Token(d => d.Claims.Remove("nonce")));
        await Bad(Token(d => d.Claims.Remove("sub")));
        // Fremder Schlüssel mit derselben Kennung, ohne Signatur und mit dem Clientschlüssel signiert.
        await Bad(Token(by: new(new RsaSecurityKey(RSA.Create(2048)) { KeyId = "a" }, SecurityAlgorithms.RsaSha256)));
        await Bad(Token(by: new(new SymmetricSecurityKey(new byte[64]) { KeyId = "a" }, SecurityAlgorithms.HmacSha256)));
        var parts = Token().Split('.');
        await Bad($"{Base64UrlEncoder.Encode("{\"alg\":\"none\"}")}.{parts[1]}.");
        await Bad($"{parts[0]}.{Base64UrlEncoder.Encode(Base64UrlEncoder.Decode(parts[1]).Replace("anna", "adam"))}.{parts[2]}");
    }

    [Fact]
    public async Task Bei_mehreren_Verzeichnissen_muss_der_Aussteller_zum_Verzeichnis_passen()
    {
        var c = Open with { Address = "https://login.microsoftonline.com/organizations/v2.0" };
        const string issuer = "https://login.microsoftonline.com/{tenantid}/v2.0";
        var (mine, other) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        string For(string tid) => Token(d => { d.Issuer = issuer.Replace("{tenantid}", mine); d.Claims["tid"] = tid; d.Claims["oid"] = "7"; d.Claims["preferred_username"] = "anna@firma.example"; });
        var who = OidcClient.Identity(c, await Validate(For(mine), c, issuer));
        Assert.Equal(($"{mine}/7", mine, "firma.example"), (who.Subject, who.Tenant, who.Domain));
        await Assert.ThrowsAsync<SignInException>(() => Validate(For(other), c, issuer));
    }

    [Fact]
    public async Task Eine_nicht_bestaetigte_Adresse_zaehlt_nicht()
    {
        var who = OidcClient.Identity(Open, await Validate(Token(d => d.Claims["email_verified"] = false)));
        Assert.Equal(("", ""), (who.Mail, who.Domain));
        // Ein Google-Konto mit Firmenadresse gehört erst mit „hd“ zur Firma.
        var google = Open with { Address = "https://accounts.google.com" };
        Assert.Equal("", OidcClient.Identity(google, await Validate(Token())).Domain);
        Assert.Equal("example.de", OidcClient.Identity(google, await Validate(Token(d => d.Claims["hd"] = "example.de"))).Domain);
    }

    [Fact]
    public void Wo_sich_jeder_ein_Konto_anlegt_braucht_es_eine_Eingrenzung()
    {
        var c = Open with { Create = true, Role = Role };
        Assert.Null(c.Problem(ProviderKinds.OpenId));
        Assert.NotNull((c with { Role = null }).Problem(ProviderKinds.OpenId));
        Assert.NotNull((c with { ByGroup = true }).Problem(ProviderKinds.OpenId));
        var google = c with { Address = "https://accounts.google.com" };
        Assert.NotNull(google.Problem(ProviderKinds.OpenId));
        Assert.Null((google with { Domains = ["example.de"] }).Problem(ProviderKinds.OpenId));
        Assert.Null((google with { Create = false }).Problem(ProviderKinds.OpenId));
        var github = c with { Address = "https://github.com" };
        Assert.NotNull(github.Problem(ProviderKinds.GitHub));
        Assert.Null((github with { Groups = ["firma"] }).Problem(ProviderKinds.GitHub));
        foreach (var tenant in new[] { "common", "organizations", "consumers", "Common" })
        {
            var entra = c with { Address = $"https://login.microsoftonline.com/{tenant}/v2.0", Create = false };
            Assert.NotNull(entra.Problem(ProviderKinds.OpenId));
            Assert.Null((entra with { Tenants = [Guid.NewGuid().ToString()] }).Problem(ProviderKinds.OpenId));
        }
        Assert.Null((c with { Address = $"https://login.microsoftonline.com/{Guid.NewGuid()}/v2.0" }).Problem(ProviderKinds.OpenId));
    }

    [Theory]
    [InlineData("http://sso.example.de")]
    [InlineData("https://name:wort@sso.example.de")]
    [InlineData("ftp://sso.example.de")]
    [InlineData("sso.example.de")]
    public void Nur_sichere_Adressen(string address) => Assert.NotNull((Open with { Address = address }).Problem(ProviderKinds.OpenId));

    [Fact]
    public void Eingrenzung_und_Rolle_nach_Gruppe()
    {
        var who = new ExternalIdentity("1", "anna", "", "Anna", ["it", "alle"]) { Domain = "example.de", Tenant = "t" };
        Assert.Null(ExternalSignIn.Refusal(new(), who));
        Assert.Null(ExternalSignIn.Refusal(new() { Domains = ["Example.de"], Groups = ["IT"], Tenants = ["T"] }, who));
        Assert.NotNull(ExternalSignIn.Refusal(new() { Domains = ["andere.de"] }, who));
        Assert.NotNull(ExternalSignIn.Refusal(new() { Domains = ["example.de"] }, who with { Domain = "" }));
        Assert.NotNull(ExternalSignIn.Refusal(new() { Groups = ["chef"] }, who));
        Assert.NotNull(ExternalSignIn.Refusal(new() { Tenants = ["u"] }, who));
        var c = new ProviderConfig { ByGroup = true, Role = Guid.NewGuid(), Roles = [new("chef", Guid.NewGuid()), new("IT", Role)] };
        Assert.Equal(Role, ExternalSignIn.RoleFor(c, who));
        Assert.Null(ExternalSignIn.RoleFor(c, who with { Groups = ["alle"] }));
        Assert.Equal(c.Role, ExternalSignIn.RoleFor(c with { ByGroup = false }, who));
    }

    [Fact]
    public void Benutzername_aus_den_Angaben_des_Anbieters()
    {
        Assert.Equal("anna", ExternalSignIn.NameFor(new("1", " an<na> ", "", "", [])));
        Assert.Equal("anna@example.de", ExternalSignIn.NameFor(new("1", "", "anna@example.de", "", [])));
        Assert.Null(ExternalSignIn.NameFor(new("1", "", "", "", [])));
    }

    [Fact]
    public void Das_Geheimnis_steht_nur_verschluesselt_in_den_Einstellungen()
    {
        var store = new ProviderStore(new EphemeralDataProtectionProvider());
        var c = new ProviderConfig { Secret = store.Seal("streng-geheim") };
        Assert.DoesNotContain("streng-geheim", ProviderStore.Write(c));
        Assert.Equal("streng-geheim", store.Open(c));
        Assert.NotEqual(c.Connection, (c with { Address = "https://andere.example" }).Connection);
    }

    // ---- Vorgang ----

    private static DefaultHttpContext Browser(string? cookie) { var http = new DefaultHttpContext(); if (cookie is not null) http.Request.Headers.Cookie = $"{SignInStates.Cookie}={cookie}"; return http; }
    private static string CookieOf(HttpContext http) => http.Response.Headers.SetCookie.ToString().Split('=', 2)[1].Split(';')[0];

    [Fact]
    public void Ein_Vorgang_gilt_einmal_und_nur_in_diesem_Browser()
    {
        var states = new SignInStates(TimeProvider.System);
        var start = Browser(null);
        string Begin() => states.Begin(start, Guid.NewGuid(), "login", null, "/", "").State;
        var state = Begin();
        var cookie = CookieOf(start);
        Assert.Null(states.Take(Browser(null), state));
        Assert.Null(states.Take(Browser(cookie), state));
        state = states.Begin(Browser(cookie), Guid.NewGuid(), "login", null, "/", "").State;
        Assert.Null(states.Take(Browser(SignInStates.Random()), state));
        state = states.Begin(Browser(cookie), Guid.NewGuid(), "login", null, "/", "").State;
        var pending = states.Take(Browser(cookie), state);
        Assert.NotNull(pending);
        Assert.Null(states.Take(Browser(cookie), state));
        var who = new ExternalIdentity("1", "", "", "", []);
        Assert.Null(states.Redeem(Browser(null), states.Ticket(pending, who)));
        var ticket = states.Ticket(pending, who);
        Assert.NotNull(states.Redeem(Browser(cookie), ticket));
        Assert.Null(states.Redeem(Browser(cookie), ticket));
    }

    // ---- LDAP ----

    [Fact]
    public void Eingaben_koennen_den_LDAP_Filter_nicht_veraendern()
    {
        Assert.Equal(@"\2a\29\28uid=\2a", LdapClient.Escape("*)(uid=*"));
        Assert.Equal(@"\5c\00", LdapClient.Escape("\\\0"));
        Assert.Equal(@"J\c3\b6rg", LdapClient.Escape("Jörg"));
    }

    // ---- SAML ----

    private sealed class NoHttp : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new InvalidOperationException(); }
    private const string Root = "https://rmm.example.de", Idp = "https://idp.example.de/saml";
    private static readonly Guid Provider = Guid.NewGuid();

    private static X509Certificate2 Certificate()
    {
        using var rsa = RSA.Create(2048);
        using var made = new CertificateRequest("CN=idp", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private static string Metadata(X509Certificate2 c) => $"""<EntityDescriptor xmlns="urn:oasis:names:tc:SAML:2.0:metadata" entityID="{Idp}"><IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol"><KeyDescriptor use="signing"><KeyInfo xmlns="http://www.w3.org/2000/09/xmldsig#"><X509Data><X509Certificate>{Convert.ToBase64String(c.RawData)}</X509Certificate></X509Data></KeyInfo></KeyDescriptor><SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="{Idp}/login"/></IDPSSODescriptor></EntityDescriptor>""";

    /// <summary>So antwortet ein Anbieter.</summary>
    private static string Answer(X509Certificate2 by, string request, string audience, string consumer, string issuer = Idp, int minutes = 5, string format = "persistent")
    {
        var response = new Saml2AuthnResponse(new Saml2Configuration { Issuer = issuer, SigningCertificate = by, SignatureAlgorithm = SecurityAlgorithms.RsaSha256Signature })
        {
            InResponseTo = new Saml2Id(request), Status = Saml2StatusCodes.Success, Destination = new Uri(consumer),
            NameId = new Saml2NameIdentifier("a-1", new Uri($"urn:oasis:names:tc:SAML:2.0:nameid-format:{format}")),
            ClaimsIdentity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "a-1"), new("email", "anna@example.de"), new("username", "anna"), new("groups", "it"), new("groups", "alle")]),
        };
        response.CreateSecurityToken(audience, subjectConfirmationLifetime: minutes, issuedTokenLifetime: Math.Max(minutes, 1));
        var binding = new Saml2PostBinding();
        binding.Bind(response);
        return binding.XmlDocument.OuterXml;
    }

    private static async Task<ExternalIdentity> Read(X509Certificate2 trusted, string xml, string request = "_r")
    {
        var pending = new PendingSignIn(Provider, "login", null, "/", [], "", "", SamlClient.Consumer(Root, Provider), DateTimeOffset.UtcNow) { Request = request };
        var row = new LoginProviderEntity { Id = Provider, Kind = ProviderKinds.Saml, ConfigJson = ProviderStore.Write(new() { Metadata = Metadata(trusted) }) };
        return await new SamlClient(new NoHttp(), TimeProvider.System).FinishAsync(row, Root, pending, new NameValueCollection { ["SAMLResponse"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml)) }, CancellationToken.None);
    }

    [Fact]
    public async Task Eine_richtige_Antwort_ueber_SAML_ergibt_den_Benutzer()
    {
        using var cert = Certificate();
        var who = await Read(cert, Answer(cert, "_r", SamlClient.EntityId(Root, Provider), SamlClient.Consumer(Root, Provider)));
        Assert.Equal(("a-1", "anna", "anna@example.de", "example.de"), (who.Subject, who.UserName, who.Mail, who.Domain));
        Assert.True(who.In("it") && who.In("alle"));
    }

    [Fact]
    public async Task Falsche_Antworten_ueber_SAML_gelten_nicht()
    {
        using var cert = Certificate();
        using var other = Certificate();
        var (audience, consumer) = (SamlClient.EntityId(Root, Provider), SamlClient.Consumer(Root, Provider));
        Task Bad(string xml) => Assert.ThrowsAsync<SignInException>(() => Read(cert, xml));
        await Bad(Answer(other, "_r", audience, consumer));
        await Bad(Answer(cert, "_andere", audience, consumer));
        await Bad(Answer(cert, "_r", "https://andere.example", consumer));
        await Bad(Answer(cert, "_r", audience, "https://andere.example/saml"));
        await Bad(Answer(cert, "_r", audience, consumer, issuer: "https://fremd.example"));
        await Bad(Answer(cert, "_r", audience, consumer, format: "transient"));
        var good = Answer(cert, "_r", audience, consumer);
        await Bad(good.Replace("anna@example.de", "chef@example.de"));
        // Signatur entfernt
        var doc = new XmlDocument(); doc.LoadXml(good);
        foreach (var s in doc.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#").Cast<XmlNode>().ToList()) s.ParentNode!.RemoveChild(s);
        await Bad(doc.OuterXml);
        // Eine zweite, erfundene Assertion vor der echten
        doc = new XmlDocument { PreserveWhitespace = true }; doc.LoadXml(good);
        var real = doc.GetElementsByTagName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion")[0]!;
        var fake = (XmlElement)real.CloneNode(true);
        fake.SetAttribute("ID", "_f"); fake.InnerXml = fake.InnerXml.Replace("anna@example.de", "chef@example.de");
        real.ParentNode!.InsertBefore(fake, real);
        await Bad(doc.OuterXml);
    }

    // ---- Wege ----

    [Fact]
    public void Umleitung_schreibt_nichts_Fremdes_in_die_Seite() => Assert.DoesNotContain("\"><script>", SignInEndpoints.Onward("/\"><script>alert(1)</script>"));
}
