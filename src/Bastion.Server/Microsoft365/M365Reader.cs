using System.Globalization;
using System.Text.Json;
using Bastion.Server.Data;
using DnsClient;
using DnsClient.Protocol;

namespace Bastion.Server.Microsoft365;

/// <summary>
/// Liest die Bereiche eines Microsoft 365. Ein Lauf merkt sich Benutzer, Gruppen und Domains, weil mehrere Bereiche sie brauchen. Inhalte von E-Mails und Dateien fragt er nie ab,
/// von Regeln im Posteingang nur, wohin sie weiterleiten.
/// </summary>
public sealed class M365Reader(M365Client client, TimeProvider time)
{
    /// <summary>Mehr Gruppen und Postfächer einzeln abzufragen, dauert zu lange.</summary>
    internal const int MostGroups = 1000, MostBoxes = 3000;
    private const string NeedsP1 = "Entra ID P1", NeedsP2 = "Entra ID P2";
    /// <summary>Vorlage „Globaler Administrator“, überall dieselbe.</summary>
    public const string GlobalAdmin = "62e90394-69f5-4237-9190-012177145e10";
    /// <summary>Vorlage „Globaler Leser“. Damit darf die Anwendung Exchange lesen und nichts ändern.</summary>
    public const string GlobalReader = "f2ef992c-3afb-46b9-b7cf-a126ee74c451";
    /// <summary>Vorlagen „Benutzeradministrator“ und „Exchange-Administrator“. Ohne sie nimmt Microsoft Kennwörter und Änderungen an Postfächern nicht an.</summary>
    public const string UserAdmin = "fe930be7-5e62-47db-91af-98c3a49a38b1", ExchangeAdmin = "29232cdf-9323-42fd-ade2-1d097af3e4de";

    /// <summary>Was ein Lauf schon weiß.</summary>
    public sealed class Known
    {
        public M365Users? Users { get; set; }
        public HashSet<string>? Domains { get; set; }
        public (List<M365User> Boxes, (int Status, JsonElement Body)[] Answers)? Rules { get; set; }
    }

    /// <summary>Rechte, die die Anwendung beim Kunden bekommt.</summary>
    /// <param name="manage">Auch die zum Ändern. Ohne sie darf sie nur lesen.</param>
        /// <param name="keys">Auch BitLocker-Schlüssel aus Entra holen.</param>
    public static IReadOnlyList<MicrosoftSetup.Permission> Permissions(bool exchange, bool manage = false, bool keys = false) =>
    [
        .. new[] { "User.Read.All", "Group.Read.All", "Directory.Read.All", "RoleManagement.Read.Directory", "Organization.Read.All", "Domain.Read.All", "Device.Read.All", "Application.Read.All", "Reports.Read.All" }.Select(p => new MicrosoftSetup.Permission(MicrosoftSetup.Graph, p)),
        .. new[] { "AuditLog.Read.All", "Policy.Read.All", "SecurityEvents.Read.All", "IdentityRiskEvent.Read.All", "IdentityRiskyUser.Read.All", "MailboxSettings.Read", "ReportSettings.Read.All", "SharePointTenantSettings.Read.All", "DeviceManagementManagedDevices.Read.All", "ServiceHealth.Read.All", "ServiceMessage.Read.All", AlertRight, TraceRight, BackupRight }
            .Select(p => new MicrosoftSetup.Permission(MicrosoftSetup.Graph, p, Optional: true)),
        .. manage ? Changing : [],
        .. keys ? new[] { new MicrosoftSetup.Permission(MicrosoftSetup.Graph, KeyRight, Optional: true) } : [],
        .. exchange || manage ? new[] { new MicrosoftSetup.Permission(MicrosoftSetup.Exchange, ExchangeRight, Optional: true) } : [],
    ];
    /// <summary>Rechte zum Ändern. Inhalte von E-Mails und Dateien gehören auch hier nicht dazu.</summary>
    public static readonly IReadOnlyList<MicrosoftSetup.Permission> Changing =
        [.. new[] { UserWrite, LicenseWrite, GroupWrite }.Select(p => new MicrosoftSetup.Permission(MicrosoftSetup.Graph, p)), .. new[] { PasswordWrite, SessionWrite, MfaWrite, ReplyWrite, IntuneWrite }.Select(p => new MicrosoftSetup.Permission(MicrosoftSetup.Graph, p, Optional: true))];
    public const string UserWrite = "User.ReadWrite.All", LicenseWrite = "LicenseAssignment.ReadWrite.All", GroupWrite = "GroupMember.ReadWrite.All", PasswordWrite = "User-PasswordProfile.ReadWrite.All", SessionWrite = "User.RevokeSessions.All",
        MfaWrite = "UserAuthenticationMethod.ReadWrite.All", ReplyWrite = "MailboxSettings.ReadWrite", IntuneWrite = "DeviceManagementManagedDevices.PrivilegedOperations.All", AlertRight = "SecurityAlert.Read.All";
    /// <summary>Wohin eine E-Mail ging, nicht was darin steht. Welche Postfächer Microsoft 365 Backup sichert. BitLocker-Schlüssel in Entra.</summary>
    public const string TraceRight = "ExchangeMessageTrace.Read.All", BackupRight = "BackupRestore-Configuration.Read.All", KeyRight = "BitlockerKey.Read.All";
    public const string ExchangeRight = "Exchange.ManageAsApp", SignInRight = "AuditLog.Read.All", RiskRight = "IdentityRiskEvent.Read.All", RiskyRight = "IdentityRiskyUser.Read.All", PolicyRight = "Policy.Read.All", ScoreRight = "SecurityEvents.Read.All",
        ReportRight = "Reports.Read.All", RuleRight = "MailboxSettings.Read", IntuneRight = "DeviceManagementManagedDevices.Read.All", HealthRight = "ServiceHealth.Read.All", NewsRight = "ServiceMessage.Read.All";

    public async Task<M365AreaData> ReadAsync(M365TenantEntity t, string area, Known known, CancellationToken ct) => area switch
    {
        M365Areas.Users => known.Users = await UsersAsync(t, ct),
        M365Areas.Security => await SecurityAsync(t, known, ct),
        M365Areas.Licenses => await LicensesAsync(t, known, ct),
        M365Areas.Mailboxes => await MailboxesAsync(t, known, ct),
        M365Areas.Storage => await StorageAsync(t, known, ct),
        M365Areas.Devices => await DevicesAsync(t, ct),
        M365Areas.Apps => await AppsAsync(t, ct),
        M365Areas.Health => await HealthAsync(t, ct),
        M365Areas.Alerts => await AlertsAsync(t, ct),
        M365Areas.Audit => await AuditAsync(t, ct),
        M365Areas.Domains => await DomainsAsync(t, known, ct),
        M365Areas.Rules => await BadRulesAsync(t, known, ct),
        M365Areas.Guard => await GuardAsync(t, ct),
        _ => throw new ArgumentException(area),
    };

    public async Task<(string Name, string Domain)> OrganizationAsync(M365TenantEntity t, CancellationToken ct)
    {
        var o = M365Client.Items(await client.GetAsync(t, "/v1.0/organization?$select=id,displayName,verifiedDomains", ct)).FirstOrDefault();
        var domain = M365Client.Items(o, "verifiedDomains").FirstOrDefault(d => Flag(d, "isDefault"));
        return (Str(o, "displayName"), Str(domain, "name"));
    }

    private async Task<M365Users> KnownUsersAsync(M365TenantEntity t, Known known, CancellationToken ct) => known.Users ??= await UsersAsync(t, ct);

    // ---- 1. Benutzer ----

    private async Task<M365Users> UsersAsync(M365TenantEntity t, CancellationToken ct)
    {
        const string Fields = "id,displayName,userPrincipalName,mail,accountEnabled,userType,createdDateTime,onPremisesSyncEnabled,assignedLicenses,department,jobTitle,usageLocation,onPremisesDomainName,onPremisesSamAccountName,onPremisesLastSyncDateTime,externalUserState";
        M365Users data = new() { SignIns = true };
        M365User Read(JsonElement u) => new(Str(u, "id"), Str(u, "displayName"), Str(u, "userPrincipalName"), Or(Str(u, "mail")), Flag(u, "accountEnabled"), Str(u, "userType") == "Guest", Flag(u, "onPremisesSyncEnabled"), At(u, "createdDateTime"),
            u.TryGetProperty("signInActivity", out var s) && s.ValueKind == JsonValueKind.Object ? Latest(At(s, "lastSuccessfulSignInDateTime"), At(s, "lastSignInDateTime"), At(s, "lastNonInteractiveSignInDateTime")) : null,
            Or(Str(u, "department")), Or(Str(u, "jobTitle")), [.. M365Client.Items(u, "assignedLicenses").Select(l => Str(l, "skuId"))]) { Location = Or(Str(u, "usageLocation")), AdDomain = Or(Str(u, "onPremisesDomainName")), AdName = Or(Str(u, "onPremisesSamAccountName")), AdSync = At(u, "onPremisesLastSyncDateTime"), Invited = Str(u, "externalUserState") == "PendingAcceptance" };
        try { data.Users = await client.AllAsync(t, $"/v1.0/users?$select={Fields},signInActivity&$top=100", Read, ct); }
        catch (M365Exception e) when (e.License || e.Forbidden)
        {
            data.SignIns = false;
            data.Closed[SignInRight] = e.License ? "license" : client.Lacks(t.Id, SignInRight) ? "right" : "other";
            if (!data.Lacks(SignInRight)) data.Notes.Add(e.License ? $"Die letzte Anmeldung zeigt Microsoft nur mit {NeedsP1} beim Kunden." : "Für die letzte Anmeldung fehlt der Anwendung bei Microsoft das Recht AuditLog.Read.All.");
            data.Users = await client.AllAsync(t, $"/v1.0/users?$select={Fields}&$top=999", Read, ct);
        }
        data.Groups = await client.AllAsync(t, "/v1.0/groups?$select=id,displayName,mail,mailEnabled,securityEnabled,groupTypes,visibility,createdDateTime,onPremisesSyncEnabled,resourceProvisioningOptions&$top=999", g =>
        {
            var types = Texts(g, "groupTypes");
            var kind = types.Contains("Unified") ? "m365" : Flag(g, "mailEnabled") ? Flag(g, "securityEnabled") ? "mail" : "list" : "security";
            return new M365Group(Str(g, "id"), Str(g, "displayName"), kind, Or(Str(g, "mail")), Texts(g, "resourceProvisioningOptions").Contains("Team"), types.Contains("DynamicMembership"), Flag(g, "onPremisesSyncEnabled"), Or(Str(g, "visibility")), At(g, "createdDateTime"));
        }, ct);
        // Beim Blättern kann Microsoft denselben Eintrag zweimal liefern.
        (data.Users, data.Groups) = ([.. data.Users.DistinctBy(u => u.Id)], [.. data.Groups.DistinctBy(g => g.Id)]);
        await MembersAsync(t, data, ct);
        await AdminsAsync(t, data, ct);
        data.Users = [.. data.Users.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)];
        return data;
    }

    private async Task MembersAsync(M365TenantEntity t, M365Users data, CancellationToken ct)
    {
        // Teams zuerst, falls es mehr Gruppen gibt, als Bastion einzeln abfragt.
        var groups = data.Groups.OrderByDescending(g => g.Team).ThenByDescending(g => g.Kind == "m365").Take(MostGroups).ToList();
        if (groups.Count < data.Groups.Count) data.Notes.Add($"Mitglieder stehen nur bei den ersten {MostGroups} Gruppen.");
        var byUser = data.Users.ToDictionary(u => u.Id, u => (User: u, In: new List<int>()));
        var at = data.Groups.Select((g, i) => (g.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var members = await client.BatchAsync(t, [.. groups.Select(g => $"/groups/{g.Id}/members?$select=id&$top=999")], ct);
        for (var i = 0; i < groups.Count; i++)
        {
            if (members[i].Status != 200) continue;
            var ids = M365Client.Items(members[i].Body).Select(m => Str(m, "id")).ToList();
            if (Str(members[i].Body, "@odata.nextLink").Length > 0) ids = await client.AllAsync(t, $"/v1.0/groups/{groups[i].Id}/members?$select=id&$top=999", m => Str(m, "id"), ct);
            groups[i].Members = ids.Count;
            foreach (var id in ids)
                if (byUser.TryGetValue(id, out var u)) { u.In.Add(at[groups[i].Id]); if (u.User.Guest) groups[i].Guests++; }
        }
        foreach (var (user, list) in byUser.Values) user.Groups = list;
        var teams = groups.Where(g => g.Kind == "m365").ToList();
        var owners = await client.BatchAsync(t, [.. teams.Select(g => $"/groups/{g.Id}/owners?$select=id,displayName&$top=100")], ct);
        for (var i = 0; i < teams.Count; i++) if (owners[i].Status == 200) teams[i].Owners = [.. M365Client.Items(owners[i].Body).Select(o => Str(o, "displayName"))];
    }

    private async Task AdminsAsync(M365TenantEntity t, M365Users data, CancellationToken ct)
    {
        try
        {
            var roles = (await client.AllAsync(t, "/v1.0/roleManagement/directory/roleDefinitions?$select=id,templateId,displayName", r => (Id: Str(r, "id"), Template: Str(r, "templateId"), Name: Str(r, "displayName")), ct)).ToDictionary(r => r.Id);
            var given = await client.AllAsync(t, "/v1.0/roleManagement/directory/roleAssignments?$expand=principal", a => a.Clone(), ct);
            var users = data.Users.ToDictionary(u => u.Id);
            foreach (var a in given)
            {
                if (!roles.TryGetValue(Str(a, "roleDefinitionId"), out var role)) continue;
                var p = a.TryGetProperty("principal", out var who) ? who : default;
                var kind = Str(p, "@odata.type") switch { "#microsoft.graph.group" => "group", "#microsoft.graph.servicePrincipal" => "app", _ => "user" };
                var id = Str(a, "principalId");
                data.Admins.Add(new(id, Str(p, "displayName") is { Length: > 0 } n ? n : id, Or(Str(p, "userPrincipalName")), kind, role.Name, role.Template == GlobalAdmin));
            }
            foreach (var g in data.Admins.GroupBy(a => a.Id)) if (users.TryGetValue(g.Key, out var user)) user.Roles = [.. g.Select(a => a.Role).Distinct().Order()];
            data.Admins = [.. data.Admins.OrderByDescending(a => a.Global).ThenBy(a => a.Role).ThenBy(a => a.Name)];
        }
        catch (M365Exception e) when (e.Forbidden) { data.Notes.Add("Admin-Rollen darf die Anwendung bei Microsoft gerade nicht lesen."); }
    }

    // ---- 2. Sicherheit ----

    /// <summary>Ein Teil, den es ohne Lizenz oder Recht nicht gibt. Dann sagt ein Hinweis, warum.</summary>
    /// <param name="right">Dieses Recht braucht es dafür bei Microsoft.</param>
    private async Task<T?> PartAsync<T>(M365TenantEntity t, M365AreaData data, string what, string right, string license, Func<Task<T>> read) where T : class
    {
        try { return await read(); }
        catch (M365Exception e) when (!e.SignIn && (e.License || e.Forbidden || (int)e.Status is 400 or 404))
        {
            // Fehlt das Recht selbst, sagt das ein gemeinsamer Hinweis für den ganzen Bereich. Mit einer Lizenz hat es dann nichts zu tun.
            var why = e.Forbidden && client.Lacks(t.Id, right) ? "right" : e.License && license.Length > 0 ? "license" : "other";
            data.Closed.TryAdd(right, why);
            if (why != "right") data.Notes.Add(why == "license" ? $"{what}: Dafür braucht der Kunde {license}." : e.Forbidden && license.Length > 0 ? $"{what}: Microsoft gibt das nicht heraus. Meist fehlt {license} beim Kunden." : $"{what}: Microsoft gibt das nicht heraus.");
            return null;
        }
    }

    private async Task<M365Security> SecurityAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        M365Security data = new();
        var users = (await KnownUsersAsync(t, known, ct)).Users.ToDictionary(u => u.Id);
        data.Mfa = await PartAsync(t, data, "Mehrfaktor je Benutzer", SignInRight, NeedsP1, () => client.AllAsync(t, "/v1.0/reports/authenticationMethods/userRegistrationDetails?$top=999", m =>
        {
            var id = Str(m, "id");
            return new M365Mfa(id, Str(m, "userDisplayName"), Str(m, "userPrincipalName"), Flag(m, "isAdmin"), Str(m, "userType") == "guest", Flag(m, "isMfaRegistered"), Texts(m, "methodsRegistered")) { Enabled = !users.TryGetValue(id, out var u) || u.Enabled };
        }, ct));
        var since = time.GetUtcNow().AddDays(-30).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        data.Risks = await PartAsync(t, data, "Verdächtige Anmeldungen", RiskRight, NeedsP1, async () => (await client.AllAsync(t, $"/v1.0/identityProtection/riskDetections?$filter=detectedDateTime ge {since}&$top=500", r =>
        {
            var place = r.TryGetProperty("location", out var l) ? l : default;
            return new M365Risk(Str(r, "id"), At(r, "detectedDateTime"), Str(r, "userDisplayName"), Str(r, "userPrincipalName"), Str(r, "riskEventType"), Str(r, "riskLevel"), Str(r, "riskState"), Or(Str(r, "ipAddress")), Or(Str(place, "city")), Or(Str(place, "countryOrRegion")));
        }, ct, most: 2000)).OrderByDescending(r => r.At).ToList());
        data.RiskyUsers = await PartAsync(t, data, "Gefährdete Konten", RiskyRight, NeedsP2, () => client.AllAsync(t, "/v1.0/identityProtection/riskyUsers?$filter=riskState eq 'atRisk' or riskState eq 'confirmedCompromised'&$top=500",
            r => new M365RiskyUser(Str(r, "userDisplayName"), Str(r, "userPrincipalName"), Str(r, "riskLevel"), Str(r, "riskState"), At(r, "riskLastUpdatedDateTime")), ct, most: 2000));
        data.Policies = await PartAsync(t, data, "Regeln für den Zugriff", PolicyRight, NeedsP1, () => client.AllAsync(t, "/v1.0/identity/conditionalAccess/policies", Policy, ct));
        data.Defaults = await PartAsync(t, data, "Sicherheitsstandards", PolicyRight, "", async () => (object)Flag(await client.GetAsync(t, "/v1.0/policies/identitySecurityDefaultsEnforcementPolicy?$select=isEnabled", ct), "isEnabled")) as bool?;
        data.Basics = await PartAsync(t, data, "Vorgaben für Benutzer und Gäste", PolicyRight, "", async () => Basics(await client.GetAsync(t, "/v1.0/policies/authorizationPolicy", ct)));
        if (t.Exchange) try { data.SmtpAuth = (await client.ExchangeAsync(t, "Get-TransportConfig", new Dictionary<string, object?>(), ct)).Select(c => c.TryGetProperty("SmtpClientAuthenticationDisabled", out var off) && off.ValueKind is JsonValueKind.True or JsonValueKind.False ? (bool?)(off.ValueKind == JsonValueKind.False) : null).FirstOrDefault(); }
            // Ohne diese Angabe steht im Sollzustand „nicht bekannt“.
            catch (M365Exception) { }
        data.Score = await PartAsync(t, data, "Sicherheitsbewertung (Secure Score)", ScoreRight, "", () => ScoreAsync(t, ct));
        return data;
    }

    /// <summary>Die Rolle, die Gäste mit Mitgliedern gleichstellt.</summary>
    private const string MemberRole = "a0b1b346-4d3e-4e8b-98f8-753987be4970";
    internal static M365Basics Basics(JsonElement policy)
    {
        // Je nach Version der Schnittstelle kommt die eine Richtlinie allein oder als Liste.
        var p = M365Client.Items(policy).FirstOrDefault() is { ValueKind: JsonValueKind.Object } first ? first : policy;
        var usual = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("defaultUserRolePermissions", out var d) ? d : default;
        return new(Texts(usual, "permissionGrantPoliciesAssigned").Any(g => g.StartsWith("ManagePermissionGrantsForSelf", StringComparison.OrdinalIgnoreCase)), Flag(usual, "allowedToCreateApps"), Str(p, "allowInvitesFrom"), Str(p, "guestUserRoleId").Equals(MemberRole, StringComparison.OrdinalIgnoreCase));
    }

    internal static M365Policy Policy(JsonElement p)
    {
        var conditions = p.TryGetProperty("conditions", out var c) ? c : default;
        var users = conditions.ValueKind == JsonValueKind.Object && conditions.TryGetProperty("users", out var u) ? u : default;
        var apps = conditions.ValueKind == JsonValueKind.Object && conditions.TryGetProperty("applications", out var a) ? a : default;
        var grant = p.TryGetProperty("grantControls", out var g) ? g : default;
        var (who, what) = (Texts(users, "includeUsers"), Texts(apps, "includeApplications"));
        List<string> controls = [.. Texts(grant, "builtInControls")];
        if (grant.ValueKind == JsonValueKind.Object && grant.TryGetProperty("authenticationStrength", out var strength) && strength.ValueKind == JsonValueKind.Object) controls.Add("strength");
        return new(Str(p, "displayName"), Str(p, "state") switch { "enabled" => "enabled", "enabledForReportingButNotEnforced" => "report", _ => "disabled" }, who.Contains("All"), who.Count(x => Guid.TryParse(x, out _)), Texts(users, "includeGroups").Count,
            Texts(users, "excludeUsers").Count + Texts(users, "excludeGroups").Count, what.Contains("All"), what.Count(x => x is not ("All" or "None")), controls, At(p, "modifiedDateTime") ?? At(p, "createdDateTime"))
        { Legacy = Texts(conditions, "clientAppTypes") is { Count: > 0 } types && types.Contains("other") && types.All(x => x is "other" or "exchangeActiveSync") };
    }

    private async Task<M365Score> ScoreAsync(M365TenantEntity t, CancellationToken ct)
    {
        var score = M365Client.Items(await client.GetAsync(t, "/v1.0/security/secureScores?$top=1", ct)).FirstOrDefault();
        if (score.ValueKind != JsonValueKind.Object) throw new M365Exception("", System.Net.HttpStatusCode.NotFound);
        var profiles = (await client.AllAsync(t, "/v1.0/security/secureScoreControlProfiles?$top=500", p => (Id: Str(p, "id"), Title: Str(p, "title"), Service: Or(Str(p, "service")), Max: Number(p, "maxScore"), Url: Link(Str(p, "actionUrl")), Fix: Or(Plain(Str(p, "remediation"), 1500)), Gone: Flag(p, "deprecated")), ct))
            .Where(p => p.Id.Length > 0).DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        var tips = M365Client.Items(score, "controlScores").Select(c => (Name: Str(c, "controlName"), Points: Number(c, "score"))).Where(c => profiles.TryGetValue(c.Name, out var p) && !p.Gone)
            .Select(c => { var p = profiles[c.Name]; return new M365Tip(p.Title, p.Service, c.Points, p.Max, p.Url, p.Fix); }).OrderByDescending(x => x.Gain).ToList();
        return new(Number(score, "currentScore"), Number(score, "maxScore"), At(score, "createdDateTime"), tips);
    }

    // ---- 3. Lizenzen ----

    private async Task<M365Licenses> LicensesAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        M365Licenses data = new()
        {
            Skus = await client.AllAsync(t, "/v1.0/subscribedSkus", s =>
            {
                var units = s.TryGetProperty("prepaidUnits", out var p) ? p : default;
                var (part, bought) = (Str(s, "skuPartNumber"), (int)Number(units, "enabled"));
                return new M365Sku(Str(s, "skuId"), part, M365Skus.Name(part), bought, (int)Number(s, "consumedUnits"), (int)Number(units, "warning"), (int)Number(units, "suspended"), M365Skus.Free(part, bought));
            }, ct),
        };
        data.Terms = await PartAsync(t, data, "Laufzeit der Abos", "Organization.Read.All", "", () => client.AllAsync(t, "/v1.0/directory/subscriptions", s =>
            new M365Term(Str(s, "skuPartNumber"), M365Skus.Name(Str(s, "skuPartNumber")), (int)Number(s, "totalLicenses"), Str(s, "status"), Flag(s, "isTrial"), At(s, "nextLifecycleDateTime"), At(s, "createdDateTime")), ct)) ?? [];
        var paid = data.Skus.Where(s => !s.Gratis).ToDictionary(s => s.Id, s => s.Name);
        data.Skus = [.. data.Skus.OrderBy(s => s.Gratis).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];
        data.Idle = [.. (await KnownUsersAsync(t, known, ct)).Users.Where(u => !u.Enabled).Select(u => new M365Idle(u.Name, u.Upn, [.. u.Skus.Select(s => paid.GetValueOrDefault(s)).OfType<string>()]) { Id = u.Id }).Where(u => u.Licenses.Count > 0)];
        return data;
    }

    // ---- 4. Postfächer ----

    private async Task<bool> ConcealedAsync(M365TenantEntity t, CancellationToken ct)
    {
        try { return Flag(await client.GetAsync(t, "/v1.0/admin/reportSettings", ct), "displayConcealedNames"); }
        catch (M365Exception e) when (!e.SignIn) { return false; }
    }

    internal const string HiddenNote = "Microsoft zeigt hier statt der Namen nur Platzhalter. Schalte die Namen ein, dafür meldet sich einmal ein Administrator des Kunden an. Danach dauert es bis zu zwei Tage, bis sie erscheinen. Von Hand geht es im Microsoft 365 Admin Center unter Einstellungen › Organisationseinstellungen › Berichte.";

    private async Task<M365Mailboxes> MailboxesAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        M365Mailboxes data = new() { Hidden = await ConcealedAsync(t, ct) };
        var users = (await KnownUsersAsync(t, known, ct)).Users;
        var domains = await OwnDomainsAsync(t, known, ct);
        List<Box> own = [];
        // Exchange kennt die Art und die Weiterleitung am Postfach. Ohne diesen Zugang fragt Bastion die Art einzeln bei Graph ab.
        Dictionary<string, string> kinds = new(StringComparer.OrdinalIgnoreCase);
        if (t.Exchange) own = await ExchangeAsync(t, data, domains, kinds, ct);
        else data.Notes.Add("Weiterleitungen, die ein Administrator am Postfach eingestellt hat, liest Bastion hier nicht. Beim Verbinden wurde das abgewählt.");
        // Verbirgt der Bericht die Namen, fragt Bastion Exchange nach der Größe. Dort stehen sie immer.
        if (data.Hidden && own.Count is > 0 and <= MostSizes && await SizesAsync(t, own, ct) is { } sizes) { (data.Boxes, data.Hidden) = (sizes, false); }
        else if (data.Hidden) data.Notes.Add(HiddenNote);
        var report = data.Boxes.Count > 0 ? [] : await PartAsync(t, data, "Größe der Postfächer", ReportRight, "", () => client.ReportAsync(t, "getMailboxUsageDetail(period='D7')", ct)) ?? [];
        var boxes = users.Where(u => !u.Guest && u.Mail is not null).Take(MostBoxes).ToList();
        if (kinds.Count == 0)
        {
            var purposes = await client.BatchAsync(t, [.. boxes.Select(u => $"/users/{u.Id}/mailboxSettings/userPurpose")], ct);
            for (var i = 0; i < boxes.Count; i++) if (purposes[i].Status == 200) kinds[boxes[i].Upn] = Str(purposes[i].Body, "value") switch { "user" or "linked" => "user", "shared" => "shared", "room" => "room", "equipment" => "equipment", _ => "" };
        }
        if (data.Boxes.Count == 0) data.Boxes = [.. report.Where(r => !Yes(r, "Is Deleted")).Select(r =>
        {
            var upn = Cell(r, "User Principal Name");
            return new M365Mailbox(Cell(r, "Display Name") is { Length: > 0 } n ? n : upn, upn, kinds.GetValueOrDefault(upn, ""), Whole(r, "Storage Used (Byte)"), Whole(r, "Prohibit Send Quota (Byte)"), Whole(r, "Item Count"), Yes(r, "Has Archive"), Day(r, "Last Activity Date"), Day(r, "Created Date"));
        }).OrderByDescending(b => b.Percent ?? -1).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
        await RulesAsync(t, data, known, domains, ct);
        await BackupAsync(t, data, users, ct);
        return data;
    }

    /// <summary>Ein Postfach, wie Exchange es kennt.</summary>
    private sealed record Box(string Id, string Name, string Upn, string Kind, long Quota, bool Archive, DateOnly? Created);
    /// <summary>Bei mehr Postfächern dauert es zu lange, Exchange nach jeder Größe zu fragen.</summary>
    internal const int MostSizes = 500;

    internal static string Kind(string type) => type switch { "UserMailbox" or "LinkedMailbox" => "user", "SharedMailbox" => "shared", "RoomMailbox" => "room", "EquipmentMailbox" => "equipment", _ => "" };

    /// <summary>Wohin ein Postfach weiterleitet. Leer = nirgendwohin.</summary>
    internal static string Forward(JsonElement mailbox) => Str(mailbox, "ForwardingSmtpAddress") is { Length: > 0 } smtp ? smtp.Replace("smtp:", "", StringComparison.OrdinalIgnoreCase) : Str(mailbox, "ForwardingAddress");

    private async Task<List<Box>> ExchangeAsync(M365TenantEntity t, M365Mailboxes data, HashSet<string> domains, Dictionary<string, string> kinds, CancellationToken ct)
    {
        List<Box> list = [];
        try
        {
            foreach (var m in await client.ExchangeAsync(t, "Get-Mailbox", new Dictionary<string, object?> { ["ResultSize"] = "Unlimited" }, ct, "UserPrincipalName,DisplayName,RecipientTypeDetails,ForwardingSmtpAddress,ForwardingAddress,DeliverToMailboxAndForward,ProhibitSendQuota,ArchiveStatus,WhenMailboxCreated,ExternalDirectoryObjectId"))
            {
                var (upn, name) = (Str(m, "UserPrincipalName"), Str(m, "DisplayName"));
                if (upn.Length == 0) continue;
                kinds[upn] = Kind(Str(m, "RecipientTypeDetails"));
                list.Add(new(Str(m, "ExternalDirectoryObjectId") is { Length: > 0 } id ? id : upn, name.Length > 0 ? name : upn, upn, kinds[upn], Bytes(Str(m, "ProhibitSendQuota")), Str(m, "ArchiveStatus") == "Active", At(m, "WhenMailboxCreated") is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null));
                if (Forward(m) is { Length: > 0 } to) data.Forwards.Add(new(name, upn, to, "mailbox", External(to, domains), Flag(m, "DeliverToMailboxAndForward"), true));
            }
        }
        catch (M365Exception e) when (!e.SignIn || kinds.Count == 0)
        {
            data.Closed[ExchangeRight] = "other";
            data.Notes.Add("Exchange gibt die Weiterleitungen am Postfach nicht heraus. Direkt nach dem Verbinden kann das bis zu einem Tag dauern. Bleibt es dabei, fehlt der Anwendung die Rolle „Globaler Leser“, dann verbinde neu.");
        }
        return list;
    }

    /// <returns>null = Exchange gibt die Größen nicht heraus.</returns>
    private async Task<List<M365Mailbox>?> SizesAsync(M365TenantEntity t, List<Box> boxes, CancellationToken ct)
    {
        System.Collections.Concurrent.ConcurrentBag<M365Mailbox> found = [];
        try
        {
            await Parallel.ForEachAsync(boxes, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (b, stop) =>
            {
                JsonElement s;
                // Ein Postfach, in dem noch nie etwas war, hat keine Zahlen.
                try { s = (await client.ExchangeAsync(t, "Get-MailboxStatistics", new Dictionary<string, object?> { ["Identity"] = b.Id }, stop)).FirstOrDefault(); }
                catch (M365Exception e) when ((int)e.Status is 400 or 404) { s = default; }
                var used = At(s, "LastUserActionTime") ?? At(s, "LastLogonTime");
                found.Add(new(b.Name, b.Upn, b.Kind, SizeOf(s), b.Quota, (long)Number(s, "ItemCount"), b.Archive, used is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null, b.Created));
            });
        }
        catch (M365Exception e) when (!e.SignIn) { return null; }
        return [.. found.OrderByDescending(b => b.Percent ?? -1).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Größe eines Postfachs aus Exchange. Je nach Weg steht sie als Text da oder eine Ebene tiefer.</summary>
    internal static long SizeOf(JsonElement statistics) => Str(statistics, "TotalItemSize") is { Length: > 0 } text ? Bytes(text) : statistics.ValueKind == JsonValueKind.Object && statistics.TryGetProperty("TotalItemSize", out var size) ? Bytes(Str(size, "Value")) : 0;

    /// <summary>„49.5 GB (53,150,220,288 bytes)“</summary>
    internal static long Bytes(string text)
    {
        var from = text.IndexOf('(', StringComparison.Ordinal);
        return from >= 0 && long.TryParse(new string([.. text[from..].Where(char.IsAsciiDigit)]), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private async Task RulesAsync(M365TenantEntity t, M365Mailboxes data, Known known, HashSet<string> domains, CancellationToken ct)
    {
        var (boxes, answers) = await InboxRulesAsync(t, known, ct);
        // Konten ohne Postfach antworten mit 404, das allein heißt nichts.
        if (answers.Any(a => a.Status == 403) && !answers.Any(a => a.Status == 200))
        {
            data.Closed[RuleRight] = client.Lacks(t.Id, RuleRight) ? "right" : "other";
            if (!data.Lacks(RuleRight)) data.Notes.Add("Weiterleitungen aus Regeln im Posteingang darf die Anwendung bei Microsoft nicht lesen.");
            return;
        }
        for (var i = 0; i < boxes.Count; i++)
        {
            if (answers[i].Status != 200) continue;
            foreach (var rule in M365Client.Items(answers[i].Body))
            {
                if (!rule.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Object) continue;
                foreach (var (kind, keeps) in new[] { ("forwardTo", true), ("forwardAsAttachmentTo", true), ("redirectTo", false) })
                    foreach (var to in M365RuleJudge.Targets(actions, kind))
                        data.Forwards.Add(new(boxes[i].Name, boxes[i].Upn, to, "rule", External(to, domains), keeps, Flag(rule, "isEnabled")));
            }
        }
        data.Forwards = [.. data.Forwards.OrderByDescending(f => f.External && f.Enabled).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Die Regeln aller Postfächer. Ein Lauf fragt sie nur einmal ab. Von den Bedingungen kommen nur die Wörter mit, nach denen sie suchen.</summary>
    private async Task<(List<M365User> Boxes, (int Status, JsonElement Body)[] Answers)> InboxRulesAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        if (known.Rules is { } done) return done;
        // Zwischendurch reicht eine Liste der Konten, Gruppen und Rollen braucht es dafür nicht.
        var users = known.Users?.Users ?? await client.AllAsync(t, "/v1.0/users?$select=id,displayName,userPrincipalName,mail,userType&$top=999", u => new M365User(Str(u, "id"), Str(u, "displayName"), Str(u, "userPrincipalName"), Or(Str(u, "mail")), true, Str(u, "userType") == "Guest", false, null, null, null, null, []), ct);
        var boxes = users.Where(u => !u.Guest && u.Mail is not null).Take(MostBoxes).ToList();
        var answers = await client.BatchAsync(t, [.. boxes.Select(u => $"/users/{u.Id}/mailFolders/inbox/messageRules?$select=id,displayName,isEnabled,conditions,actions")], ct);
        known.Rules = (boxes, answers);
        return (boxes, answers);
    }

    /// <summary>Microsoft 365 Backup kostet extra und ist meist nicht gebucht. Dann antwortet Microsoft mit einem Fehler, und das ist in Ordnung.</summary>
    private async Task BackupAsync(M365TenantEntity t, M365Mailboxes data, List<M365User> users, CancellationToken ct)
    {
        try
        {
            var safe = (await client.AllAsync(t, "/v1.0/solutions/backupRestore/protectionUnits/microsoft.graph.mailboxProtectionUnit", u => (Id: Str(u, "directoryObjectId"), State: Str(u, "status")), ct)).Where(u => u.State == "protected").Select(u => u.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = users.Where(u => safe.Contains(u.Id)).Select(u => u.Upn).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var b in data.Boxes) b.Safe = names.Contains(b.Upn);
        }
        catch (M365Exception e) when (!e.SignIn) { if (e.Forbidden && client.Lacks(t.Id, BackupRight)) data.Closed[BackupRight] = "right"; }
    }

    // ---- Verdächtige Regeln ----

    /// <summary>Ordner, die Graph nur mit einem Recht auf E-Mails beim Namen nennt. Exchange sagt ihn auch so.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Tenant, string Rule, string Folder), string> _folders = new();
    private const int MostFolders = 100;

    private async Task<M365Rules> BadRulesAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        M365Rules data = new();
        var domains = await OwnDomainsAsync(t, known, ct);
        var (boxes, answers) = await InboxRulesAsync(t, known, ct);
        if (answers.Any(a => a.Status == 403) && !answers.Any(a => a.Status == 200))
        {
            data.Closed[RuleRight] = client.Lacks(t.Id, RuleRight) ? "right" : "other";
            return data;
        }
        var (asked, silent) = (0, !t.Exchange);
        for (var i = 0; i < boxes.Count; i++)
        {
            if (answers[i].Status != 200) continue;
            var rules = M365Client.Items(answers[i].Body).ToList();
            List<JsonElement>? named = null;
            foreach (var rule in rules)
            {
                string? folder = null;
                if (Str(rule.TryGetProperty("actions", out var actions) ? actions : default, "moveToFolder") is { Length: > 0 } place)
                {
                    var key = (t.Id, Str(rule, "id"), place);
                    if (!_folders.TryGetValue(key, out folder) && !silent && (named is not null || asked++ < MostFolders))
                    {
                        try { named ??= await client.ExchangeAsync(t, "Get-InboxRule", new Dictionary<string, object?> { ["Mailbox"] = boxes[i].Id }, ct); }
                        catch (M365Exception e) when (!e.SignIn) { silent = e.Forbidden; named = []; }
                        folder = named.Where(n => Str(n, "Name") == Str(rule, "displayName")).Select(n => Str(n, "MoveToFolder")).FirstOrDefault(n => n.Length > 0);
                        if (folder is not null) _folders[key] = folder;
                    }
                }
                if (M365RuleJudge.Judge(rule, boxes[i], folder, domains) is { } found) data.Rules.Add(found);
            }
        }
        data.Rules = [.. data.Rules.OrderByDescending(r => r.Enabled).ThenByDescending(r => r.Weight).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
        return data;
    }

    /// <summary>Regel → Name des Ordners, in den sie verschiebt, für ein Postfach.</summary>
    internal async Task<Dictionary<string, string>> RuleFoldersAsync(M365TenantEntity t, string user, CancellationToken ct)
        => (await client.ExchangeAsync(t, "Get-InboxRule", new Dictionary<string, object?> { ["Mailbox"] = user }, ct)).Select(n => (Name: Str(n, "Name"), Folder: Str(n, "MoveToFolder"))).Where(n => n.Folder.Length > 0).GroupBy(n => n.Name).ToDictionary(g => g.Key, g => g.First().Folder);

    // ---- Notfall-Admin ----

    private async Task<M365Guard> GuardAsync(M365TenantEntity t, CancellationToken ct)
    {
        M365Guard data = new();
        foreach (var id in M365Target.Emergency(t))
            if (await PartAsync(t, data, "Anmeldungen", SignInRight, NeedsP1, () => SignInsAsync(t, id, 30, 50, ct)) is { } found) data.SignIns.AddRange(found); else break;
        data.SignIns = [.. data.SignIns.OrderByDescending(s => s.At)];
        return data;
    }

    /// <summary>Die letzten Anmeldungen eines Kontos.</summary>
    internal Task<List<M365SignIn>> SignInsAsync(M365TenantEntity t, string user, int days, int most, CancellationToken ct)
        => client.AllAsync(t, $"/v1.0/auditLogs/signIns?$filter=userId eq '{Uri.EscapeDataString(user)}' and createdDateTime ge {Time(time.GetUtcNow().AddDays(-days))}&$orderby=createdDateTime desc&$top={most}", s =>
        {
            var (status, place) = (s.TryGetProperty("status", out var x) ? x : default, s.TryGetProperty("location", out var l) ? l : default);
            var ok = Number(status, "errorCode") == 0;
            return new M365SignIn(Str(s, "id"), Str(s, "userId"), Str(s, "userDisplayName"), Str(s, "userPrincipalName"), At(s, "createdDateTime"), ok, ok ? null : Or(Str(status, "failureReason")), Or(Str(s, "appDisplayName")), Or(Str(s, "ipAddress")), Or(Str(place, "city")), Or(Str(place, "countryOrRegion")));
        }, ct, most: most);

    /// <summary>Liegt das Ziel außerhalb? Eine Weiterleitung ohne @ zeigt auf einen Kontakt oder ein Postfach im Verzeichnis.</summary>
    internal static bool External(string address, IReadOnlySet<string> domains) => address.LastIndexOf('@') is var at and >= 0 && !domains.Contains(address[(at + 1)..].Trim().ToLowerInvariant());

    private async Task<HashSet<string>> OwnDomainsAsync(M365TenantEntity t, Known known, CancellationToken ct)
        => known.Domains ??= [.. (await client.AllAsync(t, "/v1.0/domains?$select=id", d => Str(d, "id").ToLowerInvariant(), ct))];

    // ---- 5. OneDrive, SharePoint, Teams ----

    private async Task<M365Storage> StorageAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        M365Storage data = new() { Hidden = await ConcealedAsync(t, ct) };
        if (data.Hidden) data.Notes.Add(HiddenNote);
        var groups = (await KnownUsersAsync(t, known, ct)).Groups;
        var drives = await PartAsync(t, data, "OneDrive", ReportRight, "", () => client.ReportAsync(t, "getOneDriveUsageAccountDetail(period='D7')", ct)) ?? [];
        data.Drives = [.. drives.Where(r => !Yes(r, "Is Deleted")).Select(r => new M365Drive(Cell(r, "Owner Display Name"), Cell(r, "Owner Principal Name"), Whole(r, "Storage Used (Byte)"), Whole(r, "Storage Allocated (Byte)"), Whole(r, "File Count"), Day(r, "Last Activity Date"))).OrderByDescending(d => d.Used)];
        var byMail = groups.Where(g => g.Mail is not null).GroupBy(g => g.Mail!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        var sites = await PartAsync(t, data, "SharePoint", ReportRight, "", () => client.ReportAsync(t, "getSharePointSiteUsageDetail(period='D7')", ct)) ?? [];
        data.Sites = [.. sites.Where(r => !Yes(r, "Is Deleted")).Select(r =>
        {
            var (url, owner, mail) = (Cell(r, "Site URL"), Cell(r, "Owner Display Name"), Cell(r, "Owner Principal Name"));
            // Seit einiger Zeit lässt Microsoft die Adresse oft leer. Bei Seiten von Teams hilft dann das Postfach der Gruppe.
            var name = byMail.GetValueOrDefault(mail) ?? (url.TrimEnd('/') is { Length: > 0 } u && Uri.TryCreate(u, UriKind.Absolute, out var a) ? Uri.UnescapeDataString(a.AbsolutePath.Trim('/').Split('/')[^1]) is { Length: > 0 } last ? last : a.Host : owner);
            return new M365Site(name, Link(url), Or(owner), Whole(r, "Storage Used (Byte)"), Whole(r, "Storage Allocated (Byte)"), Whole(r, "File Count"), Day(r, "Last Activity Date"), Or(Cell(r, "Root Web Template")), Or(Cell(r, "External Sharing")), r.ContainsKey("Anonymous Link Count") ? (int)Whole(r, "Anonymous Link Count") : null);
        }).OrderByDescending(s => s.Used)];
        data.Teams = [.. groups.Where(g => g.Team).Select(g => new M365Team(g.Name, g.Mail, g.Visibility, g.Owners, g.Members, g.Guests, g.Created)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)];
        data.Sharing = await PartAsync(t, data, "Vorgabe für Freigaben nach außen", "SharePointTenantSettings.Read.All", "", async () => Str(await client.GetAsync(t, "/v1.0/admin/sharepoint/settings", ct), "sharingCapability") switch
        {
            "disabled" => "disabled", "existingExternalUserSharingOnly" => "existing", "externalUserSharingOnly" => "guests", "externalUserAndGuestSharing" => "anyone", _ => "",
        }) is { Length: > 0 } sharing ? sharing : null;
        return data;
    }

    // ---- 6. Geräte ----

    private async Task<M365Devices> DevicesAsync(M365TenantEntity t, CancellationToken ct)
    {
        M365Devices data = new();
        var intune = await PartAsync(t, data, "Geräte aus Intune", IntuneRight, "Intune", () => client.AllAsync(t, "/v1.0/deviceManagement/managedDevices?$select=id,azureADDeviceId,deviceName,serialNumber,operatingSystem,osVersion,complianceState,lastSyncDateTime,userDisplayName,userPrincipalName,model,manufacturer,managedDeviceOwnerType,isEncrypted,enrolledDateTime", d => d.Clone(), ct));
        data.Intune = intune is { Count: > 0 };
        var byDevice = (intune ?? []).Where(d => Guid.TryParse(Str(d, "azureADDeviceId"), out var g) && g != Guid.Empty).GroupBy(d => Str(d, "azureADDeviceId"), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.MaxBy(d => At(d, "lastSyncDateTime")), StringComparer.OrdinalIgnoreCase);
        M365Device Make(JsonElement d, JsonElement m)
        {
            var user = Str(m, "userDisplayName") is { Length: > 0 } n ? n : Str(m, "userPrincipalName");
            var known = m.ValueKind == JsonValueKind.Object;
            return new(Str(d, "deviceId") is { Length: > 0 } id ? id : Str(m, "azureADDeviceId") is { Length: > 0 } other && other != Guid.Empty.ToString() ? other : Str(m, "id"), Str(d, "displayName") is { Length: > 0 } name ? name : Str(m, "deviceName"),
                Platform(Str(m, "operatingSystem") is { Length: > 0 } os ? os : Str(d, "operatingSystem")), Or(Str(m, "osVersion") is { Length: > 0 } v ? v : Str(d, "operatingSystemVersion")),
                Str(d, "trustType") switch { "AzureAd" => "entra", "ServerAd" => "hybrid", "Workplace" => "registered", _ => "" }, d.ValueKind != JsonValueKind.Object || Flag(d, "accountEnabled"), known || Flag(d, "isManaged"),
                Latest(At(d, "approximateLastSignInDateTime"), At(m, "lastSyncDateTime")), known ? Str(m, "complianceState") switch { "compliant" => "compliant", "noncompliant" => "noncompliant", "inGracePeriod" => "grace", "conflict" => "conflict", "error" => "error", _ => "unknown" } : null,
                Or(Str(m, "serialNumber")), Or(user), Or(Str(m, "manufacturer") is { Length: > 0 } maker ? maker : Str(d, "manufacturer")), Or(Str(m, "model") is { Length: > 0 } model ? model : Str(d, "model")), known && m.TryGetProperty("isEncrypted", out _) ? Flag(m, "isEncrypted") : null,
                known ? Str(m, "managedDeviceOwnerType") == "personal" : null, At(d, "registrationDateTime") ?? At(m, "enrolledDateTime")) { Intune = known ? Or(Str(m, "id")) : null, Upn = Or(Str(m, "userPrincipalName")) };
        }
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        await foreach (var d in client.ListAsync(t, "/v1.0/devices?$select=id,deviceId,displayName,operatingSystem,operatingSystemVersion,isManaged,accountEnabled,approximateLastSignInDateTime,trustType,manufacturer,model,registrationDateTime&$top=999", ct))
        {
            var id = Str(d, "deviceId");
            seen.Add(id);
            data.Devices.Add(Make(d, byDevice.GetValueOrDefault(id)));
        }
        data.Devices.AddRange((intune ?? []).Where(m => !seen.Contains(Str(m, "azureADDeviceId"))).Select(m => Make(default, m)));
        data.Devices = [.. data.Devices.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
        return data;
    }

    private static string Platform(string os) => os.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) && !os.Contains("Phone", StringComparison.OrdinalIgnoreCase) ? "Windows" : os.StartsWith("Mac", StringComparison.OrdinalIgnoreCase) ? "macOS" : os.StartsWith("Linux", StringComparison.OrdinalIgnoreCase) ? "Linux"
        : os.StartsWith("Android", StringComparison.OrdinalIgnoreCase) ? "Android" : os is "iPhone" or "IPhone" || os.StartsWith("iOS", StringComparison.OrdinalIgnoreCase) ? "iOS" : os is "IPad" or "iPad" || os.StartsWith("iPadOS", StringComparison.OrdinalIgnoreCase) ? "iPadOS" : os;

    // ---- 7. Apps ----

    private async Task<M365Apps> AppsAsync(M365TenantEntity t, CancellationToken ct)
    {
        M365Apps data = new();
        static IEnumerable<M365Key> Keys(JsonElement a) => M365Client.Items(a, "passwordCredentials").Select(k => new M365Key(Or(Str(k, "displayName")), At(k, "endDateTime"), true))
            .Concat(M365Client.Items(a, "keyCredentials").Where(k => Str(k, "usage") is not "Sign").Select(k => new M365Key(Or(Str(k, "displayName")), At(k, "endDateTime"), false)));
        var own = (await client.AllAsync(t, "/v1.0/applications?$select=id,appId,displayName,createdDateTime,passwordCredentials,keyCredentials&$top=999", a => (App: Str(a, "appId"), Name: Str(a, "displayName"), Created: At(a, "createdDateTime"), Keys: Keys(a).ToList()), ct)).DistinctBy(a => a.App).ToDictionary(a => a.App);
        var services = await client.AllAsync(t, "/v1.0/servicePrincipals?$select=id,appId,displayName,accountEnabled,appOwnerOrganizationId,publisherName,verifiedPublisher,createdDateTime,servicePrincipalType,passwordCredentials,keyCredentials&$top=999", s => s.Clone(), ct);

        // Rechte ohne Benutzer: an den Diensten von Microsoft, die zählen.
        Dictionary<string, List<string>> access = [];
        foreach (var api in services.Where(s => Str(s, "appId") is MicrosoftSetup.Graph or MicrosoftSetup.Exchange or "00000003-0000-0ff1-ce00-000000000000" or "00000002-0000-0000-c000-000000000000"))
        {
            var roles = M365Client.Items(await client.GetAsync(t, $"/v1.0/servicePrincipals/{Str(api, "id")}?$select=id,appRoles", ct), "appRoles").ToDictionary(r => Str(r, "id"), r => Str(r, "value"));
            await foreach (var g in client.ListAsync(t, $"/v1.0/servicePrincipals/{Str(api, "id")}/appRoleAssignedTo?$top=999", ct))
                if (Str(g, "principalType") == "ServicePrincipal" && roles.TryGetValue(Str(g, "appRoleId"), out var right) && right.Length > 0) Add(access, Str(g, "principalId"), right);
        }
        Dictionary<string, List<string>> delegated = [];
        HashSet<string> everyone = [];
        await foreach (var g in client.ListAsync(t, "/v1.0/oauth2PermissionGrants?$top=999", ct))
        {
            foreach (var right in Str(g, "scope").Split(' ', StringSplitOptions.RemoveEmptyEntries)) Add(delegated, Str(g, "clientId"), right);
            if (Str(g, "consentType") == "AllPrincipals") everyone.Add(Str(g, "clientId"));
        }

        foreach (var s in services)
        {
            var (id, app) = (Str(s, "id"), Str(s, "appId"));
            var mine = own.Remove(app, out var made);
            // Eigene Dienste von Microsoft sind hunderte und gehören zum Produkt.
            if (!mine && (Str(s, "appOwnerOrganizationId") is "f8cdef31-a31e-4b4a-93e4-5f571e91255a" or "72f988bf-86f1-41af-91ab-2d7cd011db47" || Str(s, "servicePrincipalType") is not "Application")) continue;
            var (a, d) = (access.GetValueOrDefault(id) ?? [], delegated.GetValueOrDefault(id) ?? []);
            var publisher = s.TryGetProperty("verifiedPublisher", out var v) ? Str(v, "displayName") : "";
            data.Apps.Add(new(app, Str(s, "displayName"), mine, Flag(s, "accountEnabled"), Or(publisher.Length > 0 ? publisher : Str(s, "publisherName")), publisher.Length > 0, made.Created ?? At(s, "createdDateTime"),
                Sorted((made.Keys ?? []).Concat(Keys(s))), [.. a.Distinct().Order()], [.. d.Distinct().Order()], everyone.Contains(id)) { Strong = app != t.App && a.Any(Strong) });
        }
        // Angelegt, aber hier nie angemeldet.
        foreach (var made in own.Values) data.Apps.Add(new(made.App, made.Name, true, true, null, false, made.Created, Sorted(made.Keys), [], [], false));
        data.Apps = [.. data.Apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
        return data;

        static void Add(Dictionary<string, List<string>> to, string id, string right) { if (to.TryGetValue(id, out var list)) list.Add(right); else to[id] = [right]; }
        static IReadOnlyList<M365Key> Sorted(IEnumerable<M365Key> keys) => [.. keys.OrderBy(k => k.End ?? DateTimeOffset.MaxValue)];
    }

    /// <summary>Rechte ohne Benutzer, mit denen eine App viel anrichten oder fremde Inhalte lesen kann.</summary>
    internal static bool Strong(string right) => right.StartsWith("full_access", StringComparison.OrdinalIgnoreCase) || right.EndsWith("FullControl.All", StringComparison.OrdinalIgnoreCase)
        || right is "Mail.Read" or "Mail.ReadWrite" or "Mail.Send" or "Files.Read.All" or "Sites.Read.All" or "Chat.Read.All" or "Calendars.ReadWrite" or "Exchange.ManageAsApp" or "Sites.Manage.All" or "Contacts.ReadWrite"
        || right.EndsWith(".ReadWrite.All", StringComparison.Ordinal) && right.Split('.')[0] is "Directory" or "Application" or "AppRoleAssignment" or "User" or "Group" or "GroupMember" or "Files" or "Sites" or "Device" or "Domain" or "Organization" or "Policy" or "UserAuthenticationMethod" or "DeviceManagementConfiguration" or "DeviceManagementManagedDevices"
        || right == "RoleManagement.ReadWrite.Directory";

    // ---- 8. Störungen ----

    private async Task<M365Health> HealthAsync(M365TenantEntity t, CancellationToken ct)
    {
        M365Health data = new();
        var since = time.GetUtcNow().AddDays(-14);
        data.Services = await PartAsync(t, data, "Zustand der Dienste", HealthRight, "", () => client.AllAsync(t, "/v1.0/admin/serviceAnnouncement/healthOverviews", s => new M365Service(Str(s, "service"), Str(s, "status")), ct)) ?? [];
        data.Issues = (await PartAsync(t, data, "Störungen", HealthRight, "", () => client.AllAsync(t, $"/v1.0/admin/serviceAnnouncement/issues?$filter=lastModifiedDateTime ge {since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&$top=100",
            i => new M365Issue(Str(i, "id"), Str(i, "title"), Str(i, "service"), Or(Str(i, "feature")), Str(i, "classification") == "incident", Flag(i, "isResolved") ? "resolved" : Str(i, "status"), At(i, "startDateTime"), At(i, "lastModifiedDateTime"), Or(Plain(Str(i, "impactDescription"), 600))), ct, most: 1000)) ?? [])
            .OrderBy(i => i.Status == "resolved").ThenByDescending(i => i.Incident).ThenByDescending(i => i.Start).ToList();
        var months = time.GetUtcNow().AddDays(-60);
        // Nur Überschriften und Termine. Den ganzen Text liest man bei Microsoft.
        data.Messages = (await PartAsync(t, data, "Geplante Änderungen", NewsRight, "", () => client.AllAsync(t, "/v1.0/admin/serviceAnnouncement/messages?$select=id,title,category,services,isMajorChange,actionRequiredByDateTime,startDateTime,endDateTime,lastModifiedDateTime&$orderby=lastModifiedDateTime desc&$top=100",
            m => new M365Message(Str(m, "id"), Str(m, "title"), Str(m, "category"), Texts(m, "services"), Flag(m, "isMajorChange"), At(m, "actionRequiredByDateTime"), At(m, "startDateTime"), At(m, "lastModifiedDateTime")), ct, most: 500)) ?? [])
            .Where(m => m.Changed >= months || m.Act >= time.GetUtcNow()).OrderByDescending(m => m.Changed).ToList();
        return data;
    }

    // ---- 9. Meldungen von Defender ----

    private async Task<M365Alerts> AlertsAsync(M365TenantEntity t, CancellationToken ct)
    {
        M365Alerts data = new();
        var since = Time(time.GetUtcNow().AddDays(-30));
        data.Alerts = [.. (await PartAsync(t, data, "Meldungen von Defender", AlertRight, "", () => client.AllAsync(t, $"/v1.0/security/alerts_v2?$filter=createdDateTime ge {since}&$top=200",
            a => new M365Alert(Str(a, "id"), Str(a, "title"), Or(Plain(Str(a, "description"), 1200)), Str(a, "severity"), Str(a, "status"), Or(Str(a, "category")), Source(Str(a, "serviceSource")), At(a, "createdDateTime"), At(a, "lastUpdateDateTime"), Or(Str(a, "assignedTo")), Or(Plain(Str(a, "recommendedActions"), 1500)), Link(Str(a, "alertWebUrl")), Who(a)), ct, most: 2000)) ?? [])
            .DistinctBy(a => a.Id).OrderBy(a => !a.Open).ThenByDescending(a => a.Rank).ThenByDescending(a => a.At)];
        return data;
    }

    private static string Source(string service) => service switch
    {
        "microsoftDefenderForEndpoint" => "Defender for Endpoint", "microsoftDefenderForIdentity" => "Defender for Identity", "microsoftDefenderForCloudApps" => "Defender for Cloud Apps", "microsoftDefenderForOffice365" => "Defender for Office 365", "microsoft365Defender" => "Defender XDR",
        "azureAdIdentityProtection" => "Entra ID Protection", "microsoftAppGovernance" => "App Governance", "dataLossPrevention" or "microsoftDataLossPrevention" => "Purview", "microsoftDefenderForCloud" => "Defender for Cloud", "microsoftSentinel" => "Sentinel", "" or "unknown" or "unknownFutureValue" => "Microsoft", _ => service,
    };

    /// <summary>Benutzer und Geräte, um die es geht.</summary>
    private static List<string> Who(JsonElement alert)
    {
        List<string> list = [];
        foreach (var e in M365Client.Items(alert, "evidence"))
        {
            if (Str(e, "deviceDnsName") is { Length: > 0 } device) list.Add(device);
            else if (Str(e, "primaryAddress") is { Length: > 0 } box) list.Add(box);
            else if (e.TryGetProperty("userAccount", out var user) && (Str(user, "userPrincipalName") is { Length: > 0 } upn ? upn : Str(user, "accountName")) is { Length: > 0 } name) list.Add(name);
        }
        return [.. list.Distinct(StringComparer.OrdinalIgnoreCase).Take(10)];
    }

    // ---- 10. Änderungsprotokoll ----

    /// <summary>Ohne Entra ID P1 behält Microsoft nur sieben Tage.</summary>
    internal const int AuditDays = 30, MostChanges = 3000;

    private async Task<M365Audit> AuditAsync(M365TenantEntity t, CancellationToken ct)
    {
        M365Audit data = new();
        var since = Time(time.GetUtcNow().AddDays(-AuditDays));
        data.Changes = await PartAsync(t, data, "Änderungsprotokoll", SignInRight, "", () => client.AllAsync(t, $"/v1.0/auditLogs/directoryAudits?$filter=activityDateTime ge {since}&$orderby=activityDateTime desc&$top=500", Change, ct, most: MostChanges)) ?? [];
        if (data.Changes.Count >= MostChanges) data.Notes.Add($"Zu sehen sind die neuesten {MostChanges} Änderungen.");
        return data;
    }

    private static M365Change Change(JsonElement a)
    {
        var by = a.TryGetProperty("initiatedBy", out var i) ? i : default;
        var (user, app) = (Part(by, "user"), Part(by, "app"));
        var name = Str(user, "displayName") is { Length: > 0 } n ? n : Str(user, "userPrincipalName") is { Length: > 0 } u ? u : Str(app, "displayName");
        List<M365ChangeTarget> targets = [.. M365Client.Items(a, "targetResources").Take(20).Select(r => new M365ChangeTarget(Str(r, "displayName") is { Length: > 0 } d ? d : Str(r, "userPrincipalName") is { Length: > 0 } p ? p : Str(r, "id"), Str(r, "type"),
            [.. M365Client.Items(r, "modifiedProperties").Select(m => new M365ChangeValue(Str(m, "displayName"), Value(Str(m, "oldValue")), Value(Str(m, "newValue")))).Where(m => Shown(m) && (m.Before ?? m.After) is not null).Take(20)]))];
        return new(Str(a, "id"), At(a, "activityDateTime"), Str(a, "activityDisplayName"), Str(a, "category"), Str(a, "loggedByService"), Str(a, "result") is not "failure" and not "timeout", Or(Plain(Str(a, "resultReason"), 300)), name, Or(Str(user, "userPrincipalName")), user.ValueKind != JsonValueKind.Object, Or(Str(user, "ipAddress")), targets);

        static JsonElement Part(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
        // Microsoft verpackt jeden Wert noch einmal als JSON.
        static string? Value(string text)
        {
            if (text is "" or "null" or "[]" or "\"\"") return null;
            text = text.Trim('"');
            return text.Length > 300 ? text[..299] + "…" : text;
        }
        // Telefonnummern und Schlüssel aus der Anmeldung gehören nicht in Bastion.
        static bool Shown(M365ChangeValue v) => !new[] { "StrongAuth", "Password", "Secret", "Key", "Credential", "TargetId", "Phone", "Included Updated Properties" }.Any(w => v.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    // ---- 11. Domains ----

    private async Task<M365Domains> DomainsAsync(M365TenantEntity t, Known known, CancellationToken ct)
    {
        M365Domains data = new();
        var dns = new LookupClient(new LookupClientOptions { UseCache = false, Timeout = TimeSpan.FromSeconds(4), Retries = 1, ThrowDnsErrors = false });
        var domains = await client.AllAsync(t, "/v1.0/domains?$select=id,isVerified,isDefault,isInitial,authenticationType,supportedServices", d => d.Clone(), ct);
        known.Domains = [.. domains.Select(d => Str(d, "id").ToLowerInvariant())];
        foreach (var d in domains)
        {
            var name = Str(d, "id");
            var verified = Flag(d, "isVerified");
            // Um die Domains von Microsoft kümmert sich Microsoft.
            var mail = verified && Texts(d, "supportedServices").Contains("Email") && !name.EndsWith(".onmicrosoft.com", StringComparison.OrdinalIgnoreCase);
            data.Domains.Add(new(name, verified, Flag(d, "isDefault"), Flag(d, "isInitial"), Str(d, "authenticationType") == "Federated", mail,
                mail ? Spf(await TextsAsync(dns, name, ct)) : null, mail ? await DkimAsync(dns, name, ct) : null, mail ? Dmarc(await DmarcAsync(dns, name, ct)) : null));
        }
        data.Domains = [.. data.Domains.OrderByDescending(d => d.Default).ThenBy(d => d.Initial).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
        return data;
    }

    /// <summary>null = der Nameserver antwortet nicht. Das ist etwas anderes als „gibt es nicht“.</summary>
    private static async Task<List<string>?> TextsAsync(LookupClient dns, string name, CancellationToken ct)
    {
        try
        {
            var answer = await dns.QueryAsync(name, QueryType.TXT, cancellationToken: ct);
            return answer.HasError && answer.Header.ResponseCode is not DnsHeaderResponseCode.NotExistentDomain ? null : [.. answer.Answers.TxtRecords().Select(r => string.Concat(r.Text).Replace("\0", "", StringComparison.Ordinal))];
        }
        catch (DnsResponseException) { return null; }
    }

    /// <summary>Ohne eigenen Eintrag gilt der der Domain darüber.</summary>
    private static async Task<List<string>?> DmarcAsync(LookupClient dns, string name, CancellationToken ct)
    {
        var own = await TextsAsync(dns, $"_dmarc.{name}", ct);
        if (own is null || own.Any(r => r.StartsWith("v=DMARC1", StringComparison.OrdinalIgnoreCase)) || name.Split('.') is not { Length: > 2 } parts) return own;
        return await TextsAsync(dns, $"_dmarc.{parts[^2]}.{parts[^1]}", ct);
    }

    private static async Task<M365Dns> DkimAsync(LookupClient dns, string name, CancellationToken ct)
    {
        var (found, pointed) = (false, false);
        foreach (var selector in new[] { "selector1", "selector2" })
        {
            try
            {
                var answer = await dns.QueryAsync($"{selector}._domainkey.{name}", QueryType.TXT, cancellationToken: ct);
                if (answer.HasError && answer.Header.ResponseCode is not DnsHeaderResponseCode.NotExistentDomain) return NoDns;
                if (answer.Answers.TxtRecords().Any(r => string.Concat(r.Text).Contains("p=", StringComparison.OrdinalIgnoreCase))) found = true;
                else pointed |= answer.Answers.CnameRecords().Any();
            }
            catch (DnsResponseException) { return NoDns; }
        }
        // Microsoft wechselt zwischen beiden Schlüsseln. Einer genügt.
        return found ? new("ok", "Eingerichtet") : pointed ? new("warn", "Der Eintrag im DNS zeigt auf Microsoft, dort ist DKIM aber noch nicht eingeschaltet.") : new("warn", "Fehlt. Ausgehende E-Mails sind nicht mit der eigenen Domain unterschrieben. Einschalten im Defender-Portal unter E-Mail-Authentifizierung.");
    }

    private static readonly M365Dns NoDns = new("unknown", "Der Nameserver hat nicht geantwortet.");

    internal static M365Dns Spf(List<string>? records)
    {
        if (records is null) return NoDns;
        var spf = records.Where(r => r.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase)).ToList();
        if (spf.Count == 0) return new("bad", "Fehlt. Jeder kann E-Mails mit dieser Domain als Absender verschicken.");
        if (spf.Count > 1) return new("bad", "Es gibt mehrere SPF-Einträge. Empfänger werten dann keinen davon.", string.Join('\n', spf));
        var parts = spf[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var end = parts.LastOrDefault(p => p.EndsWith("all", StringComparison.OrdinalIgnoreCase) && p.Length <= 4)?.ToLowerInvariant();
        if (end is "+all" or "all") return new("bad", "Der Eintrag erlaubt jedem Server, mit dieser Domain zu senden (+all).", spf[0]);
        var forwarded = parts.Any(p => p.StartsWith("redirect=", StringComparison.OrdinalIgnoreCase));
        if (!forwarded && !spf[0].Contains("spf.protection.outlook.com", StringComparison.OrdinalIgnoreCase)) return new("warn", "Microsoft 365 steht nicht direkt darin (include:spf.protection.outlook.com). Senden Postfächer selbst nach außen, landen E-Mails im Spam.", spf[0]);
        if (!forwarded && end is null or "?all") return new("warn", "Der Eintrag sagt nicht, was mit fremden Absendern geschehen soll. Am Ende gehört ~all oder -all hin.", spf[0]);
        return new("ok", "Eingerichtet", spf[0]);
    }

    internal static M365Dns Dmarc(List<string>? records)
    {
        if (records is null) return NoDns;
        if (records.FirstOrDefault(r => r.StartsWith("v=DMARC1", StringComparison.OrdinalIgnoreCase)) is not { } record) return new("bad", "Fehlt. Empfänger erfahren nicht, was sie mit gefälschten E-Mails dieser Domain tun sollen.");
        var policy = record.Split(';').Select(p => p.Trim().Split('=', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals("p", StringComparison.OrdinalIgnoreCase)).Select(p => p[1].Trim().ToLowerInvariant()).FirstOrDefault();
        return policy switch
        {
            "reject" => new("ok", "Gefälschte E-Mails werden abgelehnt.", record),
            "quarantine" => new("ok", "Gefälschte E-Mails landen im Spam.", record),
            "none" => new("warn", "Nur beobachten (p=none). Gefälschte E-Mails kommen weiter an.", record),
            _ => new("bad", "Der Eintrag ist nicht vollständig, die Vorgabe (p=) fehlt.", record),
        };
    }

    // ---- Werte lesen ----

    private static string Str(JsonElement e, string name) => M365Client.Str(e, name);
    private static string? Or(string text) => text.Length > 0 ? text : null;
    private static bool Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static double Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static DateTimeOffset? At(JsonElement e, string name) => DateTimeOffset.TryParse(Str(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year > 1601 ? at : null;
    private static List<string> Texts(JsonElement e, string name) => [.. M365Client.Items(e, name).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!.Replace("\0", "", StringComparison.Ordinal))];
    private static DateTimeOffset? Latest(params DateTimeOffset?[] times) => times.Max();
    /// <summary>Nur Adressen, die ein Browser gefahrlos öffnet.</summary>
    private static string? Link(string url) => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(url, UriKind.Absolute, out _) ? url : null;
    private static string Plain(string html, int most)
    {
        var text = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", " ", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)));
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > most ? text[..(most - 1)] + "…" : text;
    }
    private static string Cell(Dictionary<string, string> row, string name) => row.GetValueOrDefault(name, "").Trim();
    private static bool Yes(Dictionary<string, string> row, string name) => Cell(row, name).Equals("True", StringComparison.OrdinalIgnoreCase);
    private static long Whole(Dictionary<string, string> row, string name) => long.TryParse(Cell(row, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    private static DateOnly? Day(Dictionary<string, string> row, string name) => DateOnly.TryParseExact(Cell(row, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
