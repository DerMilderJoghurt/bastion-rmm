using System.Security.Cryptography;
using System.Text;
using Bastion.Server;
using Bastion.Server.Api;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Bastion.Tests;

/// <summary>Anmeldung für KI-Programme (ab 0.95.0): Zurück geht es nur an erlaubte Adressen, eine Zustimmung gilt einmal, und niemand bekommt mehr Rechte als der, der zustimmt.</summary>
public sealed class McpSignInTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = T0;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static McpRules Rules(string address = "https://rmm.example.com", bool demo = false) => new(null!, Options.Create(new BastionOptions { PublicUrl = address }), new(demo), new Clock(), NullLogger<McpRules>.Instance);

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("https://chatgpt.com/connector_platform_oauth_redirect", true)]
    [InlineData("https://chatgpt.com/connector/oauth/abc123", true)]
    [InlineData("https://oauth-redirect.googleusercontent.com/r/user_bound_custom-mcp-1-rmm.example.com", true)]
    [InlineData("http://localhost:3118/callback", true)]
    [InlineData("http://127.0.0.1/callback", true)]
    [InlineData("http://[::1]:5000/", true)]
    // Fremde Programme und Umwege an erlaubten Adressen
    [InlineData("https://example.org/callback", false)]
    [InlineData("https://claude.ai/redirect?to=https://example.org", false)]
    [InlineData("https://claude.ai/api/mcp/auth_callback/../../../other", false)]
    [InlineData("https://chatgpt.com/connector/oauth/%2e%2e/%2e%2e/other", false)]
    [InlineData("https://oauth-redirect.googleusercontent.com/r/other-project", false)]
    [InlineData("https://claude.ai.example.org/api/mcp/auth_callback", false)]
    [InlineData("https://claude.ai@example.org/api/mcp/auth_callback", false)]
    [InlineData("https://claude.ai:8443/api/mcp/auth_callback", false)]
    [InlineData("https://claude.ai\\@example.org/api/mcp/auth_callback", false)]
    [InlineData("http://claude.ai/api/mcp/auth_callback", false)]
    [InlineData("http://localhost.example.org/callback", false)]
    [InlineData("http://127.0.0.2/callback", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://claude.ai/api/mcp/auth_callback#x", false)]
    [InlineData("", false)]
    public void Zurueck_geht_es_nur_an_erlaubte_Adressen(string address, bool allowed) => Assert.Equal(allowed, Rules().Allows(address));

    [Theory]
    [InlineData("http://localhost/callback", "http://localhost:41234/callback", true)]
    [InlineData("http://127.0.0.1:1/callback", "http://127.0.0.1:2/callback", true)]
    [InlineData("http://localhost/callback", "http://127.0.0.1/callback", false)]
    [InlineData("http://localhost/callback", "http://localhost/other", false)]
    [InlineData("https://claude.ai/a", "https://claude.ai/a", true)]
    [InlineData("https://claude.ai/a", "https://claude.ai/a/", false)]
    [InlineData("https://claude.ai/a", "https://claude.ai:444/a", false)]
    public void Nur_auf_dem_eigenen_PC_darf_der_Port_wechseln(string registered, string wanted, bool same) => Assert.Equal(same, McpRules.Belongs([registered], wanted));

    [Theory]
    [InlineData("https://claude.ai/oauth/claude-code-client-metadata", true)]
    [InlineData("https://chatgpt.com/oauth/client.json", true)]
    [InlineData("https://chatgpt.com", false)]
    [InlineData("https://example.org/client.json", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    [InlineData("http://claude.ai/client.json", false)]
    [InlineData("https://claude.ai:22/client.json", false)]
    public void Bastion_ruft_nur_erlaubte_Rechner_ab(string client, bool may) => Assert.Equal(may, Rules().MayAsk(client));

    [Fact]
    public void Eigene_Adressen_werden_geprueft_und_vereinheitlicht()
    {
        Assert.Equal(("ki.example.com\nki.example.org:8443/a/*", null), McpRules.CheckTargets("https://KI.example.com/, ki.example.com\nki.example.org:8443/a/*"));
        foreach (var wrong in (string[])["*", "*.example.com", "localhost", "http://ki.example.com", "ki.example.com/a?b", "ki.example.com/*/a", "a@ki.example.com"]) Assert.NotNull(McpRules.CheckTargets(wrong).Error);
    }

    [Fact]
    public void Beschreibung_eines_Programms_muss_zu_ihrer_Adresse_passen()
    {
        const string client = "https://claude.ai/oauth/x";
        Assert.Equal("Claude", McpRules.Read(client, """{"client_id":"https://claude.ai/oauth/x","client_name":"Cla\u202eude\n","redirect_uris":["http://localhost/callback"]}""")!.Name.Replace(" ", ""));
        Assert.Null(McpRules.Read(client, """{"client_id":"https://claude.ai/oauth/y","client_name":"Claude","redirect_uris":["http://localhost/callback"]}"""));
        Assert.Null(McpRules.Read(client, """{"client_id":"https://claude.ai/oauth/x","redirect_uris":["http://example.org/callback"]}"""));
        Assert.Null(McpRules.Read(client, """{"client_id":"https://claude.ai/oauth/x"}"""));
        Assert.Null(McpRules.Read(client, "<html>"));
    }

    [Fact]
    public void Ohne_HTTPS_und_in_der_Demo_gibt_es_keine_Anmeldung()
    {
        var request = new DefaultHttpContext().Request;
        Assert.Equal("https://rmm.example.com", Rules("https://rmm.example.com/").ServerFor(request));
        Assert.Null(Rules("http://rmm.example.com").ServerFor(request));
        Assert.Null(Rules(demo: true).ServerFor(request));
        Assert.Null(Rules(demo: true).ServerFor(request, connected: true));
    }

    [Fact]
    public void Ausgeschaltet_erneuern_nur_verbundene_Programme()
    {
        var rules = Rules();
        rules.Current = new(On: false);
        var request = new DefaultHttpContext().Request;
        Assert.Null(rules.ServerFor(request));
        Assert.Equal("https://rmm.example.com", rules.ServerFor(request, connected: true));
        Assert.StartsWith("Bearer error=\"invalid_token\", resource_metadata=", McpSignIn.Challenge(request, rules, invalid: true));
        Assert.Equal("Bearer realm=\"Bastion\"", McpSignIn.Challenge(request, rules, invalid: false));
    }

    [Fact]
    public void Eine_Zustimmung_gilt_einmal_und_kurz()
    {
        var clock = new Clock();
        var consents = new McpConsents(clock);
        McpConsent New() => new("x", "Claude", "Claude am Laptop", "https://claude.ai/a", "", Guid.NewGuid(), Guid.NewGuid(), "", clock.Now + McpConsents.Lifetime);
        var code = consents.Add(New());
        Assert.True(consents.Take(code).Valid);
        var (again, valid) = consents.Take(code);
        Assert.NotNull(again);
        Assert.False(valid);
        var late = consents.Add(New());
        clock.Now += McpConsents.Lifetime;
        Assert.False(consents.Take(late).Valid);
        Assert.Equal((null, false), consents.Take("erfunden"));
    }

    [Fact]
    public void Nur_wer_die_Verbindung_begonnen_hat_bekommt_die_Tokens()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        // Beispiel aus RFC 7636, Anhang B.
        Assert.True(McpConnections.Proves(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
        Assert.False(McpConnections.Proves(verifier + "x", "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
        Assert.False(McpConnections.Proves(null, ""));
        Assert.False(McpConnections.Proves("kurz", WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes("kurz")))));
    }

    [Fact]
    public void Ein_Programm_darf_nie_mehr_als_der_Benutzer()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var full = new EffectiveAccess([(Permissions.FullAccess, null)]);
        var role = new EffectiveAccess([(Permissions.DevicesView, null), (Permissions.CustomersView, a), (Permissions.CustomersView, b), (Permissions.ApiManageKeys, null)]);
        var user = new EffectiveAccess([(Permissions.DevicesView, a), (Permissions.CustomersView, b), (Permissions.UsersView, null)]);
        foreach (var both in new[] { role.Within(user), user.Within(role) })
        {
            Assert.True(both.Has(Permissions.DevicesView, a));
            Assert.False(both.Has(Permissions.DevicesView, b));
            Assert.False(both.HasGlobal(Permissions.DevicesView));
            Assert.Equal([b], both.CustomerIds(Permissions.CustomersView)!);
            Assert.False(both.HasAny(Permissions.UsersView));
            Assert.False(both.HasAny(Permissions.ApiManageKeys));
            Assert.True(role.Covers(both) && user.Covers(both));
        }
        Assert.Same(user, full.Within(user));
        Assert.Same(user, user.Within(full));
        Assert.Empty(role.Within(EffectiveAccess.None).List());
    }

    [Fact]
    public void Deaktivieren_und_neues_Kennwort_trennen()
    {
        var c = new McpConnectionEntity { CreatedUtc = T0, User = new UserEntity { PasswordChangedUtc = T0.AddDays(-1) } };
        Assert.Equal(McpConnections.Active, McpConnections.StateOf(c, true));
        Assert.Equal(McpConnections.Renew, McpConnections.StateOf(c, false));
        c.User.PasswordChangedUtc = T0.AddMinutes(1);
        Assert.Equal(McpConnections.Renew, McpConnections.StateOf(c, true));
        c.User.Disabled = true;
        Assert.Equal(McpConnections.Blocked, McpConnections.StateOf(c, true));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("https://rmm.example.com/mcp", true)]
    [InlineData("https://RMM.example.com/mcp/", true)]
    [InlineData("https://rmm.example.com", false)]
    [InlineData("https://rmm.example.org/mcp", false)]
    [InlineData("https://rmm.example.com/mcp?v=2", true)]
    [InlineData("https://rmm.example.com/mcp#x", false)]
    [InlineData("https://andere.example.com/mcp?v=2", false)]
    public void Tokens_gibt_es_nur_fuer_diesen_Server(string? resource, bool own) => Assert.Equal(own, McpSignIn.Means(resource, "https://rmm.example.com"));

    [Fact]
    public void Kennung_kommt_aus_Formular_oder_Kopfzeile()
    {
        var form = new FormCollection(new() { ["client_id"] = "a", ["client_secret"] = "b" });
        Assert.Equal(("a", "b"), McpSignIn.ClientOf("", form));
        Assert.Equal(("c:d", "e f"), McpSignIn.ClientOf("Basic " + Convert.ToBase64String("c%3Ad:e+f"u8), form));
        Assert.Equal((null, null), McpSignIn.ClientOf("Basic ???", form));
    }

    [Theory]
    [InlineData("  Claude   am Laptop ", "Claude am Laptop")]
    [InlineData("Claude\u202Eedualc", "Claude edualc")]
    [InlineData("A\nB\0C", "A B C")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Der_Name_einer_Verbindung_bleibt_eine_lesbare_Zeile(string? given, string name) => Assert.Equal(name, McpConnections.CleanName(given));

    [Fact]
    public void Der_Name_einer_Verbindung_passt_in_die_Datenbank() => Assert.True(McpConnections.CleanName(new string('x', 500)).Length <= McpConnections.NameLength);
}
