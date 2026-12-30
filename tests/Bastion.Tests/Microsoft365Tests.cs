using System.Net;
using System.Text;
using System.Text.Json;
using Bastion.Server;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.Microsoft365;
using Bastion.Server.Workflows;
using Bastion.Sensors;
using Bastion.Server.Sensors;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Microsoft 365 je Kunde (ab 0.115.0) gegen ein nachgebautes Microsoft: Anmeldung, Lesen, Sensoren und Zuordnung zu den Geräten in Bastion.</summary>
public partial class Microsoft365Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Directory = "11111111-1111-1111-1111-111111111111";

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
        // Wartezeiten gibt es im Test nicht.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => System.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
    }

    /// <summary>Antwortet wie Microsoft. Was es nicht kennt, gibt es nicht.</summary>
    private sealed class Cloud : HttpMessageHandler, IHttpClientFactory
    {
        public List<(HttpMethod Method, string Path, string? Auth, string Body)> Asked { get; } = [];
        public Dictionary<string, Func<HttpResponseMessage>> Answers { get; } = [];
        public string? SignIn { get; set; }
        public Func<string> Token { get; set; } = () => "tok";

        public Cloud On(string path, string json, int status = 200) { Answers[path] = () => Text(json, status); return this; }
        public static HttpResponseMessage Text(string text, int status = 200, string type = "application/json") => new((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, type) };
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            lock (Asked) Asked.Add((request.Method, path, request.Headers.Authorization?.Parameter, body));
            if (path.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal)) return SignIn is { } no ? Text($$"""{"error":"invalid_client","error_description":"{{no}}"}""", 401) : Text($$"""{"access_token":"{{Token()}}","expires_in":3600}""");
            if (!path.EndsWith("/$batch", StringComparison.Ordinal)) return Answer(path);
            using var doc = JsonDocument.Parse(body);
            var parts = doc.RootElement.GetProperty("requests").EnumerateArray().Select(r =>
            {
                Assert.Equal("GET", r.GetProperty("method").GetString());
                using var one = Answer("/v1.0" + r.GetProperty("url").GetString());
                return $$"""{"id":"{{r.GetProperty("id").GetString()}}","status":{{(int)one.StatusCode}},"body":{{one.Content.ReadAsStringAsync(ct).Result}}}""";
            });
            return Text($$"""{"responses":[{{string.Join(',', parts.Reverse())}}]}""");
        }

        private HttpResponseMessage Answer(string path) => Answers.Where(a => path.StartsWith(a.Key, StringComparison.Ordinal)).OrderByDescending(a => a.Key.Length).Select(a => a.Value()).FirstOrDefault() ?? Text("""{"error":{"code":"Request_ResourceNotFound","message":"nicht da"}}""", 404);
    }

    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();
    private static M365Client Client(Cloud cloud) => new(cloud, Keys, Options.Create(new BastionOptions { MicrosoftLogin = "https://login.example", MicrosoftGraph = "https://graph.example", MicrosoftExchange = "https://office.example" }), new Clock());
    private static M365TenantEntity Tenant(M365Client client, bool exchange = false) => new() { Id = Guid.NewGuid(), Directory = Directory, App = "22222222-2222-2222-2222-222222222222", Secret = client.Seal("sehr-geheim"), Exchange = exchange };

    private const string NoP1 = """{"error":{"code":"Authentication_RequestFromNonPremiumTenantOrB2CTenant","message":"Neither tenant is B2C or tenant doesn't have premium license"}}""";
    private const string NoRight = """{"error":{"code":"Authorization_RequestDenied","message":"Insufficient privileges to complete the operation."}}""";

    /// <summary>Ein kleiner Kunde: zwei Benutzer, ein gesperrter, ein Gast, ein Team und eine Gruppe.</summary>
    private static Cloud Company() => new Cloud()
        .On("/v1.0/users?", """
            {"value":[
             {"id":"u1","displayName":"Chef","userPrincipalName":"chef@firma.example","mail":"chef@firma.example","accountEnabled":true,"userType":"Member","createdDateTime":"2024-01-01T00:00:00Z","assignedLicenses":[{"skuId":"s1"}],"signInActivity":{"lastSignInDateTime":"2026-12-01T08:00:00Z","lastSuccessfulSignInDateTime":"2026-12-28T08:00:00Z"}},
             {"id":"u2","displayName":"Büro\u0000","userPrincipalName":"buero@firma.example","mail":"buero@firma.example","accountEnabled":true,"userType":"Member","createdDateTime":"2024-01-01T00:00:00Z","assignedLicenses":[{"skuId":"s1"}],"signInActivity":{"lastSignInDateTime":"2026-01-01T08:00:00Z"}}],
             "@odata.nextLink":"https://graph.example/v1.0/users-page2"}
            """)
        .On("/v1.0/users-page2", """
            {"value":[
             {"id":"u2","displayName":"Büro","userPrincipalName":"buero@firma.example","accountEnabled":true},
             {"id":"u3","displayName":"Alt","userPrincipalName":"alt@firma.example","mail":"alt@firma.example","accountEnabled":false,"userType":"Member","assignedLicenses":[{"skuId":"s1"},{"skuId":"s2"}]},
             {"id":"u4","displayName":"Gast","userPrincipalName":"gast#EXT#@firma.example","mail":"gast@partner.example","accountEnabled":true,"userType":"Guest"}]}
            """)
        .On("/v1.0/groups?", """
            {"value":[
             {"id":"g1","displayName":"VPN","securityEnabled":true,"mailEnabled":false,"groupTypes":[]},
             {"id":"g2","displayName":"Projekt","mail":"projekt@firma.example","securityEnabled":false,"mailEnabled":true,"groupTypes":["Unified"],"resourceProvisioningOptions":["Team"],"visibility":"Private"}]}
            """)
        .On("/v1.0/groups/g1/members", """{"value":[{"id":"u1"}]}""")
        .On("/v1.0/groups/g2/members", """{"value":[{"id":"u1"},{"id":"u4"}]}""")
        .On("/v1.0/groups/g2/owners", """{"value":[]}""")
        .On("/v1.0/roleManagement/directory/roleDefinitions", $$"""{"value":[{"id":"r1","templateId":"{{M365Reader.GlobalAdmin}}","displayName":"Global Administrator"},{"id":"r2","templateId":"x","displayName":"User Administrator"}]}""")
        .On("/v1.0/roleManagement/directory/roleAssignments", """
            {"value":[{"principalId":"u1","roleDefinitionId":"r1","principal":{"@odata.type":"#microsoft.graph.user","displayName":"Chef","userPrincipalName":"chef@firma.example"}},
             {"principalId":"p1","roleDefinitionId":"r2","principal":{"@odata.type":"#microsoft.graph.servicePrincipal","displayName":"Werkzeug"}}]}
            """)
        .On("/v1.0/domains?$select=id", """{"value":[{"id":"firma.example"},{"id":"firma.onmicrosoft.com"}]}""");

    private static async Task<T> ReadAsync<T>(Cloud cloud, string area, bool exchange = false) where T : M365AreaData
    {
        var client = Client(cloud);
        var data = Assert.IsType<T>(await new M365Reader(client, new Clock()).ReadAsync(Tenant(client, exchange), area, new(), default));
        // Versprochen ist: Bastion liest nur. Geschrieben wird nirgends, auch nicht aus Versehen.
        Assert.All(cloud.Asked, a => Assert.True(a.Method == HttpMethod.Get || a.Method == HttpMethod.Post && (a.Path.EndsWith("/token", StringComparison.Ordinal) || a.Path.EndsWith("/$batch", StringComparison.Ordinal) || a.Path.StartsWith("/adminapi/", StringComparison.Ordinal) && a.Body.Contains("\"CmdletName\":\"Get-", StringComparison.Ordinal)), $"{a.Method} {a.Path}"));
        return data;
    }

    // ---- Anmeldung und Abfragen ----

    [Fact]
    public async Task The_secret_only_goes_to_the_sign_in()
    {
        var cloud = Company();
        var client = Client(cloud);
        var t = Tenant(client);
        Assert.DoesNotContain("sehr-geheim", t.Secret, StringComparison.Ordinal);
        await client.GetAsync(t, "/v1.0/domains?$select=id", default);
        await client.GetAsync(t, "/v1.0/domains?$select=id", default);
        // Eine Anmeldung genügt für viele Abfragen.
        var sign = Assert.Single(cloud.Asked, a => a.Path.EndsWith("/token", StringComparison.Ordinal));
        Assert.Equal($"/{Directory}/oauth2/v2.0/token", sign.Path);
        Assert.Contains("client_secret=sehr-geheim", sign.Body, StringComparison.Ordinal);
        Assert.All(cloud.Asked.Where(a => a != sign), a => { Assert.Equal("tok", a.Auth); Assert.DoesNotContain("geheim", a.Path + a.Body, StringComparison.Ordinal); });
    }

    [Theory]
    [InlineData("AADSTS7000222: The provided client secret keys are expired.", "abgelaufen")]
    [InlineData("AADSTS700016: Application with identifier was not found", "nicht mehr")]
    [InlineData("AADSTS700027: certificate", "Zertifikat")]
    [InlineData("AADSTS99999: neu", "AADSTS99999")]
    public async Task A_refused_sign_in_says_what_to_do(string answer, string says)
    {
        var client = Client(new Cloud { SignIn = answer });
        var e = await Assert.ThrowsAsync<M365Exception>(() => client.GetAsync(Tenant(client), "/v1.0/domains", default));
        Assert.True(e.SignIn);
        Assert.Contains(says, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bastion_waits_when_Microsoft_asks_for_it()
    {
        var n = 0;
        var cloud = new Cloud();
        cloud.Answers["/v1.0/domains"] = () =>
        {
            if (n++ > 1) return Cloud.Text("""{"value":[{"id":"a.example"}]}""");
            var wait = Cloud.Text("{}", 429);
            wait.Headers.RetryAfter = new(TimeSpan.FromSeconds(7));
            return wait;
        };
        var client = Client(cloud);
        Assert.Equal("a.example", Assert.Single(await client.AllAsync(Tenant(client), "/v1.0/domains", d => M365Client.Str(d, "id"), default)));
        Assert.Equal(3, n);
    }

    [Fact]
    public async Task The_token_never_leaves_for_another_address()
    {
        // Eine nächste Seite auf einem fremden Server liest Bastion nicht.
        var cloud = new Cloud().On("/v1.0/domains", """{"value":[{"id":"a.example"}],"@odata.nextLink":"https://boese.example/v1.0/domains"}""");
        var client = Client(cloud);
        Assert.Single(await client.AllAsync(Tenant(client), "/v1.0/domains", d => 1, default));
        Assert.Equal(2, cloud.Asked.Count);

        // Berichte liegen hinter einer Umleitung. Dorthin geht es ohne Token.
        cloud = new Cloud();
        cloud.Answers["/v1.0/reports/getX"] = () => { var r = new HttpResponseMessage(HttpStatusCode.Redirect) { Content = new StringContent("") }; r.Headers.Location = new("https://reports.example/datei?sig=1"); return r; };
        cloud.Answers["/datei"] = () => Cloud.Text("\uFEFFReport Refresh Date,Name\r\n2026-12-29,\"Müller, \"\"Max\"\"\"\r\n", type: "text/csv");
        client = Client(cloud);
        Assert.Equal("Müller, \"Max\"", Assert.Single(await client.ReportAsync(Tenant(client), "getX(period='D7')", default))["name"]);
        Assert.Null(cloud.Asked[^1].Auth);
    }

    [Fact]
    public async Task Exchange_only_gets_read_commands()
    {
        var client = Client(new Cloud());
        await Assert.ThrowsAsync<ArgumentException>(() => client.ExchangeAsync(Tenant(client), "Set-Mailbox", new Dictionary<string, object?>(), default));
        // Auch die Rechte sind nur zum Lesen. Exchange.ManageAsApp allein darf nichts, dort zählt die Rolle „Globaler Leser“.
        Assert.All(M365Reader.Permissions(true).Where(p => p.Name != M365Reader.ExchangeRight), p => { Assert.Contains("Read", p.Name, StringComparison.Ordinal); Assert.DoesNotContain("Write", p.Name, StringComparison.Ordinal); });
        Assert.DoesNotContain(M365Reader.Permissions(true), p => p.Name is "Mail.Read" or "Files.Read.All" or "Sites.Read.All");
        Assert.DoesNotContain(M365Reader.Permissions(false), p => p.Name == M365Reader.ExchangeRight);
    }

    // ---- Lesen ----

    [Fact]
    public async Task Users_come_with_groups_and_roles()
    {
        var data = await ReadAsync<M365Users>(Company(), M365Areas.Users);
        Assert.True(data.SignIns);
        Assert.Empty(data.Notes);
        // Über zwei Seiten, doppelt geliefert und mit Nullzeichen: Es bleiben vier saubere Einträge.
        Assert.Equal(["Alt", "Büro", "Chef", "Gast"], data.Users.Select(u => u.Name));
        var chef = data.Users.Single(u => u.Id == "u1");
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero), chef.LastSignIn);
        Assert.Equal(["Global Administrator"], chef.Roles);
        Assert.Equal(["VPN", "Projekt"], chef.Groups.Order().Select(g => data.Groups[g].Name));
        Assert.Equal((2, 1), (data.Groups[1].Members, data.Groups[1].Guests));
        Assert.True(data.Groups[1].Team);
        Assert.Empty(data.Groups[1].Owners!);
        Assert.Equal([("Chef", "user", true), ("Werkzeug", "app", false)], data.Admins.Select(a => (a.Name, a.Kind, a.Global)));
    }

    [Fact]
    public async Task Without_the_licence_the_rest_still_comes()
    {
        var cloud = Company().On("/v1.0/reports/authenticationMethods", NoP1, 403).On("/v1.0/identityProtection/riskDetections", NoP1, 403).On("/v1.0/identityProtection/riskyUsers", NoP1, 403).On("/v1.0/identity/conditionalAccess", NoRight, 403)
            .On("/v1.0/policies/identitySecurityDefaultsEnforcementPolicy", """{"isEnabled":true}""")
            .On("/v1.0/policies/authorizationPolicy", """{"allowInvitesFrom":"everyone","guestUserRoleId":"a0b1b346-4d3e-4e8b-98f8-753987be4970","defaultUserRolePermissions":{"allowedToCreateApps":true,"permissionGrantPoliciesAssigned":["ManagePermissionGrantsForSelf.microsoft-user-default-legacy"]}}""")
            .On("/v1.0/security/secureScores", """{"value":[{"currentScore":30,"maxScore":60,"createdDateTime":"2026-12-29T00:00:00Z","controlScores":[{"controlName":"a","score":1},{"controlName":"b","score":0},{"controlName":"weg","score":0}]}]}""")
            .On("/v1.0/security/secureScoreControlProfiles", """{"value":[{"id":"a","title":"A","maxScore":2},{"id":"b","title":"B","maxScore":9,"actionUrl":"javascript:alert(1)","remediation":"<p>Tu &amp; lass</p><br/>es"},{"id":"weg","title":"W","maxScore":9,"deprecated":true}]}""");
        cloud.Answers["/v1.0/users?"] = () => cloud.Asked[^1].Path.Contains("signInActivity", StringComparison.Ordinal) ? Cloud.Text(NoP1, 403) : Cloud.Text("""{"value":[{"id":"u1","displayName":"Chef","userPrincipalName":"chef@firma.example","accountEnabled":true}]}""");
        var users = await ReadAsync<M365Users>(cloud, M365Areas.Users);
        Assert.False(users.SignIns);
        Assert.Single(users.Users);
        Assert.Contains("Entra ID P1", Assert.Single(users.Notes), StringComparison.Ordinal);

        var data = await ReadAsync<M365Security>(cloud, M365Areas.Security);
        Assert.Null(data.Mfa); Assert.Null(data.Risks); Assert.Null(data.RiskyUsers); Assert.Null(data.Policies);
        Assert.Equal(4, data.Notes.Count);
        Assert.Contains(data.Notes, n => n.Contains("Entra ID P2", StringComparison.Ordinal));
        Assert.True(data.Defaults);
        Assert.Equal(50, data.Score!.Percent);
        // Größter Gewinn zuerst, ohne Abgekündigtes. Eine Adresse, die keine Webseite ist, bleibt draußen.
        Assert.Equal(["B", "A"], data.Score.Tips.Select(t => t.Title));
        Assert.Equal(("Tu & lass es", null), (data.Score.Tips[0].Fix, data.Score.Tips[0].Url));
    }

    [Fact]
    public async Task Licences_show_what_is_free_and_what_is_wasted()
    {
        var data = await ReadAsync<M365Licenses>(Company().On("/v1.0/subscribedSkus", """
            {"value":[{"skuId":"s1","skuPartNumber":"O365_BUSINESS_PREMIUM","consumedUnits":3,"prepaidUnits":{"enabled":5,"warning":0,"suspended":0}},
             {"skuId":"s2","skuPartNumber":"FLOW_FREE","consumedUnits":1,"prepaidUnits":{"enabled":10000,"warning":0,"suspended":0}}]}
            """).On("/v1.0/directory/subscriptions", """{"value":[{"skuPartNumber":"O365_BUSINESS_PREMIUM","totalLicenses":5,"status":"Warning","isTrial":false,"nextLifecycleDateTime":"2027-01-10T00:00:00Z"}]}"""), M365Areas.Licenses);
        Assert.Equal([("s1", 2, false), ("s2", 9999, true)], data.Skus.Select(s => (s.Id, s.Free, s.Gratis)));
        // Nur bezahlte Lizenzen zählen als verschwendet.
        var idle = Assert.Single(data.Idle);
        Assert.Equal("Alt", idle.Name);
        Assert.Equal([data.Skus[0].Name], idle.Licenses);
        Assert.Equal("Warning", Assert.Single(data.Terms).Status);
    }

    private const string MailReport = "Report Refresh Date,User Principal Name,Display Name,Is Deleted,Deleted Date,Created Date,Last Activity Date,Item Count,Storage Used (Byte),Issue Warning Quota (Byte),Prohibit Send Quota (Byte),Prohibit Send/Receive Quota (Byte),Has Archive\n"
        + "2026-12-28,chef@firma.example,Chef,False,,2024-01-01,2026-12-27,1200,49000000000,48000000000,50000000000,50000000000,False\n2026-12-28,weg@firma.example,Weg,True,2026-12-01,2024-01-01,,1,1,1,1,1,False\n2026-12-28,buero@firma.example,Büro,False,,2024-01-01,2026-12-27,10,1000000000,48000000000,50000000000,50000000000,True\n";

    [Fact]
    public async Task Forwardings_come_from_the_mailbox_and_from_rules()
    {
        var cloud = Company().On("/v1.0/admin/reportSettings", """{"displayConcealedNames":false}""")
            .On("/v1.0/reports/getMailboxUsageDetail", MailReport)
            .On("/v1.0/users/u2/mailFolders/inbox/messageRules", """{"value":[{"isEnabled":true,"actions":{"forwardTo":[{"emailAddress":{"address":"Privat@Mail.Example"}}],"redirectTo":[{"emailAddress":{"address":"chef@Firma.example"}}]}},{"isEnabled":true,"actions":{"markAsRead":true}}]}""")
            .On($"/adminapi/beta/{Directory}/InvokeCommand", """
                {"value":[{"UserPrincipalName":"chef@firma.example","DisplayName":"Chef","RecipientTypeDetails":"UserMailbox","ForwardingSmtpAddress":"smtp:chef@anderswo.example","ForwardingAddress":null,"DeliverToMailboxAndForward":true},
                 {"UserPrincipalName":"buero@firma.example","DisplayName":"Büro","RecipientTypeDetails":"SharedMailbox","ForwardingSmtpAddress":null}]}
                """);
        var data = await ReadAsync<M365Mailboxes>(cloud, M365Areas.Mailboxes, exchange: true);
        Assert.Equal([("Chef", "user", 98.0), ("Büro", "shared", 2.0)], data.Boxes.Select(b => (b.Name, b.Kind, b.Percent!.Value)));
        Assert.Equal([("Privat@Mail.Example", "rule", true), ("chef@anderswo.example", "mailbox", true), ("chef@Firma.example", "rule", false)], data.Forwards.Select(f => (f.To, f.From, f.External)));
        Assert.Empty(data.Notes);

        // Ohne Exchange kommt die Art aus Graph, und die Seite sagt, was fehlt.
        cloud.Asked.Clear();
        cloud.On("/v1.0/users/u2/mailboxSettings/userPurpose", """{"value":"shared"}""").On("/v1.0/admin/reportSettings", """{"displayConcealedNames":true}""");
        data = await ReadAsync<M365Mailboxes>(cloud, M365Areas.Mailboxes);
        Assert.Equal("shared", data.Boxes.Single(b => b.Name == "Büro").Kind);
        Assert.True(data.Hidden);
        Assert.Equal(2, data.Notes.Count);
        Assert.DoesNotContain(cloud.Asked, a => a.Path.StartsWith("/adminapi", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Storage_and_teams()
    {
        var data = await ReadAsync<M365Storage>(Company().On("/v1.0/admin/sharepoint/settings", """{"sharingCapability":"externalUserAndGuestSharing"}""")
            .On("/v1.0/reports/getOneDriveUsageAccountDetail", "Owner Display Name,Owner Principal Name,Is Deleted,Last Activity Date,File Count,Storage Used (Byte),Storage Allocated (Byte)\nChef,chef@firma.example,False,2026-12-27,5,95,100\n")
            .On("/v1.0/reports/getSharePointSiteUsageDetail", "Site URL,Owner Display Name,Is Deleted,Last Activity Date,File Count,Storage Used (Byte),Storage Allocated (Byte),Root Web Template,Owner Principal Name\n,Projekt Owners,False,2026-12-27,5,10,100,Group,projekt@firma.example\nhttps://firma.sharepoint.example/sites/Alte%20Seite,Chef,False,,1,5,100,Team Site,chef@firma.example\n"), M365Areas.Storage);
        Assert.Equal(95, Assert.Single(data.Drives).Percent);
        // Microsoft lässt die Adresse oft leer, der Name kommt dann von der Gruppe.
        Assert.Equal([("Projekt", (string?)null), ("Alte Seite", "https://firma.sharepoint.example/sites/Alte%20Seite")], data.Sites.Select(s => (s.Name, s.Url)));
        Assert.Equal(("Projekt", 0), (Assert.Single(data.Teams).Name, data.Teams[0].Owners!.Count));
        Assert.Equal("anyone", data.Sharing);
    }

    [Fact]
    public async Task Entra_and_Intune_become_one_device()
    {
        var data = await ReadAsync<M365Devices>(new Cloud().On("/v1.0/devices?", """
            {"value":[{"id":"o1","deviceId":"aaaaaaaa-0000-0000-0000-000000000001","displayName":"PC-1","operatingSystem":"Windows","operatingSystemVersion":"10.0.1","trustType":"AzureAd","accountEnabled":true,"approximateLastSignInDateTime":"2026-12-20T00:00:00Z"},
             {"id":"o2","deviceId":"aaaaaaaa-0000-0000-0000-000000000002","displayName":"Handy","operatingSystem":"IPhone","trustType":"Workplace","accountEnabled":true}]}
            """).On("/v1.0/deviceManagement/managedDevices", """
            {"value":[{"id":"i1","azureADDeviceId":"AAAAAAAA-0000-0000-0000-000000000001","deviceName":"PC-1","operatingSystem":"Windows","osVersion":"10.0.26200.1","serialNumber":"SN123","complianceState":"noncompliant","lastSyncDateTime":"2026-12-29T00:00:00Z","isEncrypted":false,"managedDeviceOwnerType":"company","userDisplayName":"Chef"},
             {"id":"i2","azureADDeviceId":"00000000-0000-0000-0000-000000000000","deviceName":"Mac","operatingSystem":"macOS","complianceState":"compliant"}]}
            """), M365Areas.Devices);
        Assert.True(data.Intune);
        Assert.Equal([("Handy", "iOS"), ("Mac", "macOS"), ("PC-1", "Windows")], data.Devices.Select(d => (d.Name, d.Os)));
        var pc = data.Devices[2];
        Assert.Equal(("10.0.26200.1", "entra", "noncompliant", "SN123", false, false), (pc.Version, pc.Join, pc.Compliance, pc.Serial, pc.Encrypted, pc.Private));
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero), pc.Seen);
    }

    [Fact]
    public async Task Apps_show_rights_and_keys_but_not_the_hundreds_from_Microsoft()
    {
        var data = await ReadAsync<M365Apps>(new Cloud()
            .On("/v1.0/applications?", """{"value":[{"appId":"a1","displayName":"Eigene","createdDateTime":"2025-01-01T00:00:00Z","passwordCredentials":[{"displayName":"neu","endDateTime":"2027-05-01T00:00:00Z"},{"displayName":"alt","endDateTime":"2026-01-01T00:00:00Z"}]},{"appId":"a9","displayName":"Nie benutzt"}]}""")
            .On("/v1.0/servicePrincipals?", $$$"""
                {"value":[{"id":"graph","appId":"{{{MicrosoftSetup.Graph}}}","displayName":"Microsoft Graph","appOwnerOrganizationId":"f8cdef31-a31e-4b4a-93e4-5f571e91255a","servicePrincipalType":"Application"},
                 {"id":"p1","appId":"a1","displayName":"Eigene","accountEnabled":true,"servicePrincipalType":"Application"},
                 {"id":"p2","appId":"a2","displayName":"Fremde","accountEnabled":true,"servicePrincipalType":"Application","verifiedPublisher":{"displayName":"Anbieter GmbH"}},
                 {"id":"p3","appId":"a3","displayName":"Verwaltete Identität","servicePrincipalType":"ManagedIdentity"}]}
                """)
            .On("/v1.0/servicePrincipals/graph?", """{"id":"graph","appRoles":[{"id":"r1","value":"Mail.ReadWrite"},{"id":"r2","value":"User.Read.All"}]}""")
            .On("/v1.0/servicePrincipals/graph/appRoleAssignedTo", """{"value":[{"principalId":"p1","principalType":"ServicePrincipal","appRoleId":"r2"},{"principalId":"p2","principalType":"ServicePrincipal","appRoleId":"r1"}]}""")
            .On("/v1.0/oauth2PermissionGrants", """{"value":[{"clientId":"p1","scope":" openid User.Read ","consentType":"AllPrincipals"}]}"""), M365Areas.Apps);
        Assert.Equal(["Eigene", "Fremde", "Nie benutzt"], data.Apps.Select(a => a.Name));
        var (own, other) = (data.Apps[0], data.Apps[1]);
        Assert.Equal((true, false, true), (own.Own, own.Strong, own.Everyone));
        Assert.Equal(["alt", "neu"], own.Keys.Select(k => k.Name));
        Assert.Equal(["User.Read", "openid"], own.Delegated.Order(StringComparer.Ordinal));
        Assert.Equal((false, true, true, "Anbieter GmbH"), (other.Own, other.Strong, other.Verified, other.Publisher));
    }

    [Fact]
    public async Task Health_lists_open_trouble_first()
    {
        var data = await ReadAsync<M365Health>(new Cloud()
            .On("/v1.0/admin/serviceAnnouncement/healthOverviews", """{"value":[{"service":"Exchange Online","status":"serviceDegradation"},{"service":"Microsoft Teams","status":"serviceOperational"}]}""")
            .On("/v1.0/admin/serviceAnnouncement/issues", """{"value":[{"id":"E1","title":"fertig","service":"Exchange Online","classification":"incident","isResolved":true,"status":"serviceRestored"},{"id":"E2","title":"offen","service":"Exchange Online","classification":"incident","isResolved":false,"status":"serviceDegradation"}]}""")
            .On("/v1.0/admin/serviceAnnouncement/messages", """{"value":[{"id":"M1","title":"alt","category":"stayInformed","lastModifiedDateTime":"2026-01-01T00:00:00Z"},{"id":"M2","title":"Termin","category":"planForChange","services":["Exchange Online"],"actionRequiredByDateTime":"2027-02-01T00:00:00Z","lastModifiedDateTime":"2026-01-01T00:00:00Z"}]}"""), M365Areas.Health);
        Assert.Equal([false, true], data.Services.Select(s => s.Ok));
        Assert.Equal(["E2", "E1"], data.Issues.Select(i => i.Id));
        Assert.Equal("M2", Assert.Single(data.Messages).Id);
    }

    [Fact]
    public void Mail_records_in_the_dns_are_rated()
    {
        static string S(params string[] r) => M365Reader.Spf([.. r]).State;
        Assert.Equal("ok", S("anderes", "v=spf1 include:spf.protection.outlook.com -all"));
        Assert.Equal("ok", S("v=spf1 redirect=_spf.firma.example"));
        Assert.Equal("bad", S());
        Assert.Equal("bad", S("v=spf1 include:spf.protection.outlook.com +all"));
        Assert.Equal("bad", S("v=spf1 a -all", "v=spf1 mx -all"));
        Assert.Equal("warn", S("v=spf1 mx -all"));
        Assert.Equal("warn", S("v=spf1 include:spf.protection.outlook.com"));
        Assert.Equal("unknown", M365Reader.Spf(null).State);

        static string D(params string[] r) => M365Reader.Dmarc([.. r]).State;
        Assert.Equal("ok", D("v=DMARC1; p=reject; sp=none"));
        Assert.Equal("ok", D("v=DMARC1;p=quarantine"));
        Assert.Equal("warn", D("v=DMARC1; p=none; rua=mailto:a@firma.example"));
        Assert.Equal("bad", D("v=DMARC1; sp=reject"));
        Assert.Equal("bad", D());
    }

    [Fact]
    public void Forwarding_outside_and_strong_rights()
    {
        HashSet<string> own = ["firma.example"];
        Assert.False(M365Reader.External("a@FIRMA.example", own));
        Assert.True(M365Reader.External("a@firma.example.boese.example", own));
        Assert.False(M365Reader.External("Kontakt im Verzeichnis", own));
        Assert.True(M365Reader.Strong("Directory.ReadWrite.All"));
        Assert.True(M365Reader.Strong("Mail.Send"));
        Assert.True(M365Reader.Strong("RoleManagement.ReadWrite.Directory"));
        Assert.False(M365Reader.Strong("User.Read.All"));
        Assert.False(M365Reader.Strong("Printer.ReadWrite.All"));
    }

    // ---- Sensoren ----

    private static readonly string Folder = Path.Combine(Root(), "src", "Bastion.Server", "Checks", "Server", "sensors");
    private static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d.FullName, "BastionRmm.slnx"))) d = d.Parent!; return d.FullName; }
    private static SensorManifest Manifest(string id) => SensorPackage.Open(SensorPackage.Pack(File.ReadAllBytes(Path.Combine(Folder, id + ".json")), [])).Manifest;

    /// <summary>Mit den Angaben und Grenzwerten ab Werk.</summary>
    private static ServerMeasure Measure(string sensor, string? memory = null, DateTimeOffset? now = null, params (string Key, string Value)[] input)
    {
        var m = Manifest(sensor);
        var settings = m.Fields.Where(f => f.Default is not null).ToDictionary(f => f.Key, f => f.Default!);
        foreach (var (k, v) in input) settings[k] = v;
        return new(new(settings), now ?? Now, false, null, memory, m, m.Limits.Where(l => l.Default is not null).ToDictionary(l => l.Key, l => l.Default!.Value));
    }

    [Fact]
    public void A_new_admin_is_reported_for_some_days()
    {
        M365Users Users(params string[] who) => new() { Admins = [.. who.Select(w => new M365Admin(w, w, $"{w}@firma.example", "user", "Global Administrator", true))] };
        var first = Measure("m365-admins");
        // Beim ersten Mal ist niemand neu, sonst käme beim Verbinden gleich ein Alarm.
        Assert.Equal((SensorStatus.Ok, "1 globaler Administrator"), Said(M365AdminSensor.Judge(Users("Chef"), first)));
        var second = Measure("m365-admins", first.Memory, Now.AddHours(1));
        Assert.Equal((SensorStatus.Warning, "Neuer globaler Administrator: Eva"), Said(M365AdminSensor.Judge(Users("Chef", "Eva"), second)));
        Assert.Equal(SensorStatus.Warning, M365AdminSensor.Judge(Users("Chef", "Eva"), Measure("m365-admins", second.Memory, Now.AddDays(3))).Status);
        Assert.Equal(SensorStatus.Ok, M365AdminSensor.Judge(Users("Chef", "Eva"), Measure("m365-admins", second.Memory, Now.AddDays(9))).Status);
    }
    private static (SensorStatus, string) Said(SensorReading r) => (r.Status, r.Message);

    [Fact]
    public void Admins_without_multifactor_are_an_error()
    {
        static M365Mfa Of(string name, bool admin, bool has, bool guest = false, bool on = true) => new(name, name, $"{name}@firma.example", admin, guest, has, []) { Enabled = on };
        M365Security data = new() { Mfa = [Of("Chef", true, false), Of("Eva", false, false), Of("Gast", false, false, guest: true), Of("Weg", true, false, on: false), Of("Max", false, true)] };
        var r = M365MfaSensor.Judge(data, Measure("m365-mfa"));
        Assert.Equal((SensorStatus.Error, "Administrator ohne Mehrfaktor: Chef"), Said(r));
        Assert.Equal((1, 2), (r.Values["admins"], r.Values["users"]));
        // Ein Notfallkonto nimmt man aus.
        Assert.Equal(SensorStatus.Ok, M365MfaSensor.Judge(data, Measure("m365-mfa", input: ("allowed", "chef@firma.example"))).Status);
        // Fehlt die Lizenz, ist das kein Alarm.
        Assert.Contains("Entra ID P1", M365MfaSensor.Judge(new(), Measure("m365-mfa")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Risk_counts_open_cases_only()
    {
        static M365Risk Of(string user, string level, string state, int days) => new(user, Now.AddDays(-days), user, $"{user}@firma.example", "x", level, state, null, null, null);
        SensorReading Judge(params M365Risk[] all) => M365RiskSensor.Judge(new() { Risks = [.. all] }, Measure("m365-risk"));
        Assert.Equal((SensorStatus.Error, "Chef: Konto stark gefährdet"), Said(Judge(Of("Chef", "high", "atRisk", 1), Of("Chef", "medium", "atRisk", 2))));
        Assert.Equal(SensorStatus.Ok, Judge(Of("Chef", "low", "atRisk", 1), Of("Eva", "high", "remediated", 1), Of("Max", "high", "atRisk", 20)).Status);
    }

    [Fact]
    public void Forwards_apps_licences_and_health()
    {
        M365Mailboxes boxes = new() { Forwards = [new("Eva", "eva@firma.example", "eva@mail.example", "rule", true, true, true), new("Max", "max@firma.example", "max@mail.example", "rule", true, true, false)] };
        Assert.Equal((SensorStatus.Warning, "Eva leitet an eva@mail.example weiter"), Said(M365ForwardSensor.Judge(boxes, Measure("m365-forward"))));
        Assert.Equal(SensorStatus.Ok, M365ForwardSensor.Judge(boxes, Measure("m365-forward", input: ("allowed", "@mail.example"))).Status);

        static M365App App(string name, params int[] days) => new(name, name, true, true, null, false, null, [.. days.Select(d => new M365Key(null, Now.AddDays(d), true))], [], [], false);
        // Neben dem neuen Schlüssel liegt oft noch der alte. Gemeldet wird nur, wo keiner mehr lange gilt.
        var apps = M365AppSensor.Judge(new() { Apps = [App("Neu", -5, 300), App("Bald", 12), App("Uralt", -400)] }, Measure("m365-apps"));
        Assert.Equal(12, apps.Values["days"]);
        Assert.Contains("Bald", apps.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Uralt", apps.Message, StringComparison.Ordinal);

        M365Licenses licenses = new() { Skus = [new("1", "SPB", "Business Premium", 5, 6, 0, 0, false)], Terms = [new("SPB", "Business Premium", 5, "Suspended", false, null, null)] };
        var l = M365LicenseSensor.Judge(licenses, Measure("m365-licenses"));
        Assert.Equal(SensorStatus.Error, l.Status);
        Assert.Contains("1 mehr vergeben als gekauft", l.Message, StringComparison.Ordinal);

        M365Health health = new() { Issues = [new("E1", "Post kommt spät an", "Exchange Online", null, true, "serviceDegradation", null, null, null), new("T1", "Hinweis", "Microsoft Teams", null, false, "serviceDegradation", null, null, null)] };
        Assert.Equal((SensorStatus.Warning, "Exchange Online: Post kommt spät an"), Said(M365HealthSensor.Judge(health, Measure("m365-health"))));
        Assert.Equal(2, M365HealthSensor.Judge(health, Measure("m365-health", input: ("kind", "all"))).Values["count"]);
        Assert.Equal(SensorStatus.Ok, M365HealthSensor.Judge(health, Measure("m365-health", input: ("services", "SharePoint"))).Status);
    }

    [Fact]
    public void Full_mailboxes_and_domains()
    {
        static M365Mailbox Box(string name, long used) => new(name, $"{name}@firma.example", "user", used, 1000, 1, false, null, null);
        var full = M365MailboxSensor.Judge(new() { Boxes = [Box("Eva", 910), Box("Max", 100)] }, Measure("m365-mailbox"));
        Assert.Equal("Eva: Postfach zu 91 % voll", full.Message);
        Assert.Equal((91, 1), (full.Values["percent"], full.Values["count"]));

        M365Domains domains = new() { Domains = [new("firma.example", true, true, false, false, true, new("bad", "Fehlt."), new("warn", "Fehlt."), new("ok", "Gut", "v=DMARC1")), new("park.example", true, false, false, false, false, null, null, null)] };
        Assert.Equal((SensorStatus.Warning, "firma.example: SPF fehlt"), Said(M365DomainSensor.Judge(domains, Measure("m365-domains"))));
        Assert.Contains("DKIM fehlt", M365DomainSensor.Judge(domains, Measure("m365-domains", input: ("strict", "true"))).Message, StringComparison.Ordinal);
        Assert.Equal(SensorStatus.Ok, M365DomainSensor.Judge(domains, Measure("m365-domains", input: ("skip", "firma.example"))).Status);
    }

    [Fact]
    public void Devices_find_their_agent()
    {
        static M365Device Pc(string name, string? serial = null, string id = "x", string join = "entra", string os = "Windows", int days = 1) => new(id, name, os, null, join, true, true, Now.AddDays(-days), null, serial, null, null, null, null, null, null);
        var (one, two, three) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        M365Match match = new([new(one, "Kasse", "PC-1", null, "aaaaaaaa-0000-0000-0000-000000000001"), new(two, "Lager", "PC-2", "PF3ABC12", null), new(three, "Chef", "pc-3.firma.example", null, null)]);
        Assert.Equal(one, match.Find(Pc("UMBENANNT", id: "AAAAAAAA-0000-0000-0000-000000000001"))?.Id);
        Assert.Equal(two, match.Find(Pc("ANDERS", "pf3abc12"))?.Id);
        Assert.Equal(three, match.Find(Pc("PC-3"))?.Id);
        Assert.Null(match.Find(Pc("PC-4")));
        Assert.Null(match.Find(Pc("PC-3", os: "Android")));

        // Handys, private Geräte und lange nicht gesehene PCs brauchen keinen Agent.
        var r = M365AgentSensor.Judge(new() { Devices = [Pc("PC-3"), Pc("PC-4"), Pc("Handy", os: "iOS"), Pc("Privat", join: "registered"), Pc("Alt", days: 60)] }, match, Measure("m365-agent"));
        Assert.Equal((SensorStatus.Warning, "PC-4: Agent fehlt"), Said(r));
        Assert.Equal(2, r.Values["pcs"]);
        Assert.Equal("aaaaaaaa-0000-0000-0000-000000000001", M365Match.Ident("""{"device":{"ident":"aaaaaaaa-0000-0000-0000-000000000001"}}"""));
        Assert.Null(M365Match.Ident("kaputt"));
    }

    [Fact]
    public void Every_sensor_has_its_class_and_the_defaults_exist()
    {
        var files = System.IO.Directory.GetFiles(Folder, "m365-*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order().ToList();
        var classes = typeof(M365Sensor).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(M365Sensor))).Select(t => ((M365Sensor)Activator.CreateInstance(t)!).Id).Order().ToList();
        Assert.Equal(classes, files);
        Assert.Equal(files, files.Select(f => Manifest(f).Id));
        Assert.All(M365Sensor.Standard, s => Assert.Contains(s, files));
        Assert.All(files, f => Assert.True(M365Sensor.Is(f)));
    }

    // ---- Kacheln ----

    [Fact]
    public void Tiles_say_the_worst_first()
    {
        static M365Tile Tile(string area, object data) => M365Views.Tile(area, new() { Kind = area, AtUtc = Now, DataJson = JsonSerializer.Serialize(data, M365Areas.Json) }, null, Now);
        Assert.Equal("Noch nicht gelesen", M365Views.Tile(M365Areas.Users, null, null, Now).Text);
        Assert.Equal("Nicht lesbar", M365Views.Tile(M365Areas.Users, new() { Problem = "x" }, null, Now).Text);
        M365Security security = new() { Mfa = [new("1", "Chef", "c", true, false, false, []), new("2", "Eva", "e", false, false, false, [])] };
        Assert.Equal(("1 Administrator ohne Mehrfaktor", "bad"), (Tile(M365Areas.Security, security).Text, Tile(M365Areas.Security, security).Tone));
        M365Domains domains = new() { Domains = [new("a.example", true, true, false, false, true, new("bad", ""), null, null)] };
        Assert.Equal(("1 Domain braucht einen Eintrag im DNS", "warn"), (Tile(M365Areas.Domains, domains).Text, Tile(M365Areas.Domains, domains).Tone));
        Assert.All(M365Areas.All, a => Assert.NotEmpty(M365Views.Tile(a.Key, new() { Kind = a.Key, AtUtc = Now, DataJson = "{}" }, null, Now).Text));
    }

    private static string Jwt(params string[] roles) => $"e30.{System.Buffers.Text.Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { roles }))}.x";

    /// <summary>Neue Rechte kommen bei Microsoft erst nach und nach an. Das ist keine fehlende Lizenz und kein „alles in Ordnung“.</summary>
    [Fact]
    public async Task Rights_that_have_not_arrived_are_named()
    {
        var cloud = Company().On("/v1.0/reports/", NoRight, 403).On("/v1.0/admin/", NoRight, 403).On("/v1.0/security/", NoRight, 403).On("/v1.0/identity", NoRight, 403).On("/v1.0/policies/", NoRight, 403);
        cloud.Token = () => Jwt("User.Read.All", M365Reader.PolicyRight);
        var client = Client(cloud);
        var (t, reader) = (Tenant(client), new M365Reader(client, new Clock()));
        var security = Assert.IsType<M365Security>(await reader.ReadAsync(t, M365Areas.Security, new(), default));
        Assert.True(security.Lacks(M365Reader.SignInRight) && security.Lacks(M365Reader.ScoreRight));
        // Dieses Recht ist da, also liegt es an etwas anderem.
        Assert.Equal("other", security.Closed[M365Reader.PolicyRight]);
        Assert.DoesNotContain(security.Notes, n => n.StartsWith("Mehrfaktor", StringComparison.Ordinal));
        const string Mfa = "Microsoft hat das Recht AuditLog.Read.All noch nicht freigeschaltet. Direkt nach dem Verbinden dauert das ein paar Minuten, sonst verbinde neu.";
        Assert.Equal((SensorStatus.NotAvailable, Mfa), Said(M365MfaSensor.Judge(security, Measure("m365-mfa"))));

        var boxes = Assert.IsType<M365Mailboxes>(await reader.ReadAsync(t, M365Areas.Mailboxes, new(), default));
        Assert.Contains("Reports.Read.All", M365MailboxSensor.Judge(boxes, Measure("m365-mailbox")).Message, StringComparison.Ordinal);
        var health = Assert.IsType<M365Health>(await reader.ReadAsync(t, M365Areas.Health, new(), default));
        Assert.Equal(SensorStatus.NotAvailable, M365HealthSensor.Judge(health, Measure("m365-health")).Status);
        M365AreaEntity row = new() { Kind = M365Areas.Health, AtUtc = Now, DataJson = JsonSerializer.Serialize(health, M365Areas.Json) };
        var tile = M365Views.Tile(M365Areas.Health, row, null, Now);
        Assert.Equal((null, "Das Recht dafür fehlt noch", ""), (tile.Number, tile.Text, tile.Tone));

        Assert.StartsWith("Microsoft hat diese Rechte noch nicht freigeschaltet: ServiceHealth.Read.All, ServiceMessage.Read.All.", M365Views.RightsNote(health.Closed, Now, Now.AddMinutes(5)), StringComparison.Ordinal);
        Assert.StartsWith("Der Anwendung fehlen", M365Views.RightsNote(health.Closed, Now, Now.AddHours(3)), StringComparison.Ordinal);
        Assert.Null(M365Views.RightsNote(new Dictionary<string, string> { ["a"] = "license" }, Now, Now));
    }

    [Fact]
    public async Task The_first_reading_waits_for_the_rights()
    {
        var cloud = Company();
        var asked = 0;
        cloud.Token = () => ++asked < 3 ? Jwt("User.Read.All") : Jwt("User.Read.All", "Reports.Read.All");
        var client = Client(cloud);
        await client.SettleAsync(Tenant(client), ["User.Read.All", "Reports.Read.All"], default);
        Assert.Equal(3, asked);
        // Was nicht lesbar ist, hält niemanden auf.
        (asked, cloud.Token) = (0, () => { asked++; return "undurchsichtig"; });
        await client.SettleAsync(Tenant(client), ["Reports.Read.All"], default);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void Rules_that_stay_closed_are_not_reported_as_fine()
    {
        M365Mailboxes boxes = new() { Closed = { [M365Reader.RuleRight] = "other" } };
        Assert.Equal((SensorStatus.NotAvailable, "Microsoft gibt die Regeln im Posteingang nicht heraus."), Said(M365ForwardSensor.Judge(boxes, Measure("m365-forward"))));
        boxes = new() { Closed = { [M365Reader.ExchangeRight] = "other" } };
        Assert.Equal((SensorStatus.Ok, "Keine Regel leitet nach außen weiter. Weiterleitungen am Postfach gibt Exchange nicht heraus."), Said(M365ForwardSensor.Judge(boxes, Measure("m365-forward"))));
    }

    /// <summary>Kachel, Tabelle und Check urteilen gleich: Ein altes Abo stört nicht, solange ein aktives desselben Produkts alles deckt.</summary>
    [Fact]
    public void A_replaced_subscription_is_no_problem()
    {
        static M365Term Term(string part, string status, int total, int days) => new(part, part, total, status, false, Now.AddDays(days), null);
        static M365Licenses Of(int used, params M365Term[] terms) => new() { Skus = [new("1", "EXCHANGESTANDARD", "Exchange", 1, used, 0, 1, false), new("2", "SHAREPOINTSTANDARD", "SharePoint", 1, 1, 0, 1, false)], Terms = [.. terms] };
        static M365Tile Tile(M365Licenses d) => M365Views.Tile(M365Areas.Licenses, new() { Kind = M365Areas.Licenses, AtUtc = Now, DataJson = JsonSerializer.Serialize(d, M365Areas.Json) }, null, Now);

        var fine = Of(1, Term("EXCHANGESTANDARD", "Suspended", 1, 25), Term("SHAREPOINTSTANDARD", "Suspended", 1, 61), Term("EXCHANGESTANDARD", "Enabled", 1, 299), Term("SHAREPOINTSTANDARD", "Enabled", 1, 335));
        Assert.Equal(["replaced", "replaced", "active", "active"], fine.Terms.Select(fine.State));
        Assert.Equal((2, "0 frei", ""), (Tile(fine).Number, Tile(fine).Text, Tile(fine).Tone));
        Assert.Equal((SensorStatus.Ok, "0 Lizenzen frei"), Said(M365LicenseSensor.Judge(fine, Measure("m365-licenses"))));

        var gone = Of(1, Term("EXCHANGESTANDARD", "Suspended", 1, 25), Term("SHAREPOINTSTANDARD", "LockedOut", 1, 61));
        Assert.Equal(("2 Abos gesperrt", "bad"), (Tile(gone).Text, Tile(gone).Tone));
        var said = M365LicenseSensor.Judge(gone, Measure("m365-licenses"));
        Assert.Equal(SensorStatus.Error, said.Status);
        Assert.Contains($"EXCHANGESTANDARD: Abo gesperrt, Microsoft löscht es am {Now.AddDays(25):dd.MM.yyyy}", said.Message, StringComparison.Ordinal);

        // Das neue Abo ist zu klein, dann fehlt das alte wirklich.
        var small = Of(2, Term("EXCHANGESTANDARD", "Warning", 1, 25), Term("EXCHANGESTANDARD", "Enabled", 1, 299));
        Assert.Equal("grace", small.State(small.Terms[0]));
    }

    // ---- Verbinden ----

    private static MicrosoftSetup Setup(Cloud cloud) => new(cloud, Options.Create(new BastionOptions { MicrosoftLogin = "https://login.example", MicrosoftGraph = "https://graph.example" }), new Clock(), NullLogger<MicrosoftSetup>.Instance);
    private static readonly MicrosoftSetup.SignedIn Admin = new("admintoken", Directory, "admin@firma.example");
    private static Cloud Ready(params string[] offered) => new Cloud()
        .On($"/v1.0/servicePrincipals(appId='{MicrosoftSetup.Graph}')", JsonSerializer.Serialize(new { id = "graph", appRoles = offered.Select(o => new { id = "role-" + o, value = o }) }))
        .On($"/v1.0/servicePrincipals(appId='{MicrosoftSetup.Exchange}')", """{"id":"exo","appRoles":[{"id":"role-exo","value":"Exchange.ManageAsApp"}]}""")
        .On("/v1.0/applications", """{"id":"obj","appId":"33333333-3333-3333-3333-333333333333"}""", 201)
        .On("/v1.0/servicePrincipals(appId='33333333-3333-3333-3333-333333333333')", """{"id":"dienst"}""")
        .On("/v1.0/servicePrincipals/dienst/appRoleAssignments", "{}", 201);

    [Fact]
    public async Task Connecting_creates_an_app_that_may_only_read()
    {
        var wanted = M365Reader.Permissions(true);
        var cloud = Ready([.. wanted.Where(p => p.Resource == MicrosoftSetup.Graph && p.Name != "ReportSettings.Read.All").Select(p => p.Name)]).On("/v1.0/roleManagement/directory/roleAssignments", NoRight, 403);
        MicrosoftSetup.Ready? saved = null;
        var ready = await Setup(cloud).SetUpAsync(Admin, new("Bastion", "", wanted, Roles: [M365Reader.GlobalReader]), r => { saved = r; return Task.CompletedTask; });
        Assert.Same(saved, ready);
        // Was optional ist und nicht klappt, hält das Verbinden nicht auf.
        Assert.Equal(["ReportSettings.Read.All", M365Reader.GlobalReader], ready.Missing);
        var given = cloud.Asked.Where(a => a.Path.EndsWith("/appRoleAssignments", StringComparison.Ordinal)).ToList();
        Assert.Equal(wanted.Count - 1, given.Count);
        Assert.All(given, g => Assert.DoesNotContain("Write", g.Body, StringComparison.Ordinal));
        // Der private Schlüssel verlässt Bastion nicht.
        Assert.DoesNotContain(cloud.Asked, a => a.Body.Contains(ready.Pfx[..200], StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_connection_leaves_nothing_behind()
    {
        var cloud = Ready([.. M365Reader.Permissions(false).Select(p => p.Name)]);
        cloud.On("/v1.0/servicePrincipals/dienst/appRoleAssignments", NoRight, 403);
        var e = await Assert.ThrowsAsync<MicrosoftSetupException>(() => Setup(cloud).SetUpAsync(Admin, new("Bastion", "", M365Reader.Permissions(false)), _ => throw new InvalidOperationException("darf nicht speichern")));
        Assert.Contains("Globaler Administrator", e.Message, StringComparison.Ordinal);
        Assert.Contains(cloud.Asked, a => a.Method == HttpMethod.Delete && a.Path == "/v1.0/applications/obj");
    }

    // ---- Verwalten (ab 0.116.0) ----

    [Fact]
    public async Task Nothing_changes_while_managing_is_off()
    {
        var cloud = new Cloud();
        var client = Client(cloud);
        var t = Tenant(client);
        var no = await Assert.ThrowsAnyAsync<Exception>(() => client.ChangeAsync(t, HttpMethod.Patch, "/v1.0/users/u1", new { accountEnabled = false }, default));
        Assert.Equal(M365Client.ManageOff, no.Message);
        no = await Assert.ThrowsAnyAsync<Exception>(() => client.ExchangeChangeAsync(t, "Set-Mailbox", new Dictionary<string, object?>(), default));
        Assert.Equal(M365Client.ManageOff, no.Message);
        // Nicht einmal eine Anmeldung ging hinaus.
        Assert.Empty(cloud.Asked);

        t.Manage = true;
        cloud.On("/v1.0/users/u1", "", 204).On($"/adminapi/beta/{Directory}/InvokeCommand", """{"value":[]}""");
        await client.ChangeAsync(t, HttpMethod.Patch, "/v1.0/users/u1", new { accountEnabled = false }, default);
        await client.ExchangeChangeAsync(t, "Set-Mailbox", new Dictionary<string, object?> { ["Identity"] = "u1" }, default);
        Assert.Contains(cloud.Asked, a => a.Method == HttpMethod.Patch && a.Body.Contains("false", StringComparison.Ordinal));
        // Auch mit „Verwalten“ gehen nur die Befehle, die Bastion braucht.
        foreach (var command in new[] { "Remove-Mailbox", "New-InboxRule", "Search-Mailbox", "Get-Mailbox" }) await Assert.ThrowsAsync<ArgumentException>(() => client.ExchangeChangeAsync(t, command, new Dictionary<string, object?>(), default));
    }

    [Fact]
    public async Task A_change_is_not_sent_twice()
    {
        var cloud = new Cloud();
        var client = Client(cloud);
        var t = Tenant(client);
        t.Manage = true;
        cloud.On("/v1.0/users", """{"error":{"code":"InternalServerError","message":"x"}}""", 500);
        await Assert.ThrowsAsync<M365Exception>(() => client.ChangeAsync(t, HttpMethod.Post, "/v1.0/users", new { displayName = "x" }, default));
        Assert.Single(cloud.Asked, a => a.Path == "/v1.0/users");
    }

    [Fact]
    public void Managing_asks_for_more_rights_but_never_for_contents()
    {
        var read = M365Reader.Permissions(true).Select(p => p.Name).ToHashSet();
        var manage = M365Reader.Permissions(true, true).Select(p => p.Name).ToList();
        Assert.Equal(manage.Count, manage.Distinct().Count());
        Assert.Contains(M365Reader.UserWrite, manage);
        Assert.DoesNotContain(M365Reader.UserWrite, read);
        Assert.DoesNotContain(manage, p => p.StartsWith("Mail.", StringComparison.Ordinal) || p.StartsWith("Files.", StringComparison.Ordinal) || p.StartsWith("Sites.", StringComparison.Ordinal) || p.StartsWith("Chat", StringComparison.Ordinal) || p is "Directory.ReadWrite.All" or "RoleManagement.ReadWrite.Directory" or "Application.ReadWrite.All");
    }

    [Theory]
    [InlineData("Unable to update the specified properties for on-premises mastered Directory Sync objects or objects currently undergoing migration.", 400, "Active Directory")]
    [InlineData("Another object with the same value for property userPrincipalName already exists.", 400, "gibt es schon")]
    [InlineData("Subscription with SKU s1 does not have any available licenses.", 400, "keine mehr frei")]
    [InlineData("The specified password does not comply with password complexity requirements.", 400, "Kennwort")]
    [InlineData("Insufficient privileges to complete the operation.", 403, "verbinde dieses Microsoft 365 neu")]
    public async Task Errors_say_what_to_do(string message, int status, string says)
    {
        var cloud = new Cloud().On("/v1.0/users/u1", JsonSerializer.Serialize(new { error = new { code = "Request_BadRequest", message } }), status);
        var client = Client(cloud);
        var t = Tenant(client);
        t.Manage = true;
        var e = await Assert.ThrowsAsync<M365Exception>(() => client.ChangeAsync(t, HttpMethod.Patch, "/v1.0/users/u1", new { a = 1 }, default));
        Assert.Contains(says, M365Changes.Explain(e), StringComparison.Ordinal);
    }

    [Fact]
    public void Auto_replies_survive_the_way_through_html()
    {
        const string Text = "Hallo,\nich bin <weg> & komme \"bald\".";
        Assert.DoesNotContain("<weg>", M365Changes.ToHtml(Text), StringComparison.Ordinal);
        Assert.Equal(Text, M365Changes.FromHtml(M365Changes.ToHtml(Text)));
        Assert.Equal("Erste\nZweite", M365Changes.FromHtml("<html><head><style>p{}</style></head><body><p>Erste</p><p>Zweite</p></body></html>"));
    }

    [Fact]
    public async Task Users_say_whether_they_come_from_the_active_directory()
    {
        var cloud = Company().On("/v1.0/users-page2", """
            {"value":[{"id":"u5","displayName":"Lager","userPrincipalName":"lager@firma.example","accountEnabled":true,"userType":"Member","onPremisesSyncEnabled":true,"onPremisesDomainName":"firma.local","onPremisesSamAccountName":"lager","onPremisesLastSyncDateTime":"2026-12-30T11:30:00Z"}]}
            """);
        var data = await ReadAsync<M365Users>(cloud, M365Areas.Users);
        var ad = data.Users.Single(u => u.Name == "Lager");
        Assert.Equal((true, "firma.local", "lager", Now.AddMinutes(-30)), (ad.Synced, ad.AdDomain, ad.AdName, ad.AdSync));
        Assert.All(data.Users.Where(u => u != ad), u => Assert.True(u is { Synced: false, AdDomain: null, AdName: null }));
    }

    [Fact]
    public async Task Alerts_from_Defender_and_the_audit_log()
    {
        var cloud = Company()
            .On("/v1.0/security/alerts_v2", """
                {"value":[{"id":"a1","title":"Alt","severity":"high","status":"resolved","serviceSource":"microsoftDefenderForEndpoint","createdDateTime":"2026-12-29T00:00:00Z"},
                 {"id":"a2","title":"Regel im Postfach","description":"<b>x</b>","severity":"medium","status":"new","serviceSource":"microsoftDefenderForOffice365","createdDateTime":"2026-12-28T00:00:00Z","evidence":[{"userAccount":{"userPrincipalName":"chef@firma.example"}}]}]}
                """)
            .On("/v1.0/auditLogs/directoryAudits", """
                {"value":[{"id":"c1","activityDateTime":"2026-12-29T00:00:00Z","activityDisplayName":"Update user","category":"UserManagement","loggedByService":"Core Directory","result":"success","initiatedBy":{"user":{"displayName":"Chef","userPrincipalName":"chef@firma.example"}},
                 "targetResources":[{"displayName":"Büro","type":"User","modifiedProperties":[{"displayName":"Department","oldValue":"\"Lager\"","newValue":"\"Büro\""},{"displayName":"StrongAuthenticationPhone","newValue":"\"+49 30 1\""}]}]}]}
                """);
        var alerts = await ReadAsync<M365Alerts>(cloud, M365Areas.Alerts);
        Assert.Equal(["a2", "a1"], alerts.Alerts.Select(a => a.Id));
        Assert.Equal(["chef@firma.example"], alerts.Alerts[0].Who);
        Assert.Equal(SensorStatus.Warning, M365AlertSensor.Judge(alerts, Measure("m365-alerts")).Status);
        Assert.Equal(SensorStatus.Ok, M365AlertSensor.Judge(alerts, Measure("m365-alerts", null, null, ("level", "high"))).Status);

        var change = Assert.Single((await ReadAsync<M365Audit>(cloud, M365Areas.Audit)).Changes);
        Assert.Equal(("Chef", false, true), (change.By, change.App, change.Ok));
        // Telefonnummern aus der Anmeldung bleiben draußen.
        Assert.Equal(new M365ChangeValue("Department", "Lager", "Büro"), Assert.Single(Assert.Single(change.Targets).Values));

        // Ohne Defender beim Kunden sagt der Check nicht „alles gut“.
        cloud.On("/v1.0/security/alerts_v2", NoRight, 403);
        Assert.NotEqual(SensorStatus.Ok, M365AlertSensor.Judge(await ReadAsync<M365Alerts>(cloud, M365Areas.Alerts), Measure("m365-alerts")).Status);
    }

    [Fact]
    public void Outages_are_no_alarm_by_themselves() => Assert.DoesNotContain("m365-health", M365Sensor.Standard);

    [Fact]
    public void The_comparison_only_shows_what_Microsoft_gives_out()
    {
        Dictionary<string, double> Of(string area, object data) => M365Summary.Read(M365Summary.Of(area, JsonSerializer.Serialize(data, M365Areas.Json), Now));
        Assert.Equal(1, Of(M365Areas.Security, new M365Security { Mfa = [new("1", "A", "a@firma.example", true, false, false, []) { Enabled = true }, new("2", "B", "b@firma.example", false, false, true, []) { Enabled = true }] })[M365Summary.MfaAdmins]);
        Assert.DoesNotContain(M365Summary.Mfa, Of(M365Areas.Security, new M365Security()).Keys);
        M365Alerts closed = new();
        closed.Closed[M365Reader.AlertRight] = "other";
        Assert.Empty(Of(M365Areas.Alerts, closed));
        Assert.Null(M365Summary.Of(M365Areas.Apps, "{}", Now));
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData("", true, false)]
    [InlineData("m365", true, true)]
    [InlineData("m365", false, false)]
    [InlineData("any", true, true)]
    [InlineData("any", false, true)]
    public void Workflows_choose_between_devices_and_Microsoft_365(string of, bool cloud, bool fits)
    {
        Dictionary<string, string> with = of.Length > 0 ? new() { ["of"] = of } : [], marks = new() { ["level"] = "critical", ["name"] = "Meldungen von Defender" };
        if (cloud) marks["of"] = "m365";
        foreach (var kind in new[] { WorkflowCatalog.Alarm, WorkflowCatalog.AlarmEnd, WorkflowCatalog.Check })
            Assert.Equal(fits, WorkflowWatch.Fits(new() { Kind = kind, With = with }, new(kind, Guid.NewGuid(), Now, "x", "x", marks, new Dictionary<string, string>())));
    }
}
