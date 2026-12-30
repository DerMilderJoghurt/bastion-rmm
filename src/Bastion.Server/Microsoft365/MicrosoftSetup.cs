using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Microsoft365;

/// <summary>Das ging nicht, mit dem Grund für den Benutzer.</summary>
public sealed class MicrosoftSetupException(string message) : Exception(message);

/// <summary>
/// Meldet einen Administrator mit einem Code bei Microsoft an und legt in seinem Verzeichnis eine Anwendung für Bastion an. Benutzt von den Benachrichtigungen (ab 0.113.0) und vom
/// Auslesen je Kunde (ab 0.115.0). Die Anwendung meldet sich mit einem Zertifikat an, dessen Schlüssel Bastion nie verlässt. Die Anmeldung des Administrators wird nur dafür benutzt und nirgends gespeichert.
/// </summary>
public sealed class MicrosoftSetup(IHttpClientFactory http, IOptions<BastionOptions> options, TimeProvider time, ILogger<MicrosoftSetup> logger)
{
    /// <summary>„Microsoft Graph Command Line Tools“, die öffentliche App von Microsoft für die Verwaltung. Sie steht in jedem Verzeichnis bereit und kennt die Anmeldung mit Code.</summary>
    public const string Client = "14d82eec-204b-4c2f-b7e8-296a70dab67e";
    /// <summary>Die Kennungen dieser Anwendungen sind überall dieselben.</summary>
    public const string Graph = "00000003-0000-0000-c000-000000000000", Exchange = "00000002-0000-0ff1-ce00-000000000000";
    private const string Scopes = "openid profile https://graph.microsoft.com/Application.ReadWrite.All https://graph.microsoft.com/AppRoleAssignment.ReadWrite.All";
    /// <summary>Braucht es zusätzlich, um der Anwendung eine Rolle im Verzeichnis zu geben.</summary>
    public const string RoleScope = "https://graph.microsoft.com/RoleManagement.ReadWrite.Directory";
    /// <summary>Braucht es zusätzlich, um in den Berichten Namen statt Platzhalter zu zeigen. Nur der Administrator bekommt das Recht, nicht die Anwendung.</summary>
    public const string NamesScope = "https://graph.microsoft.com/ReportSettings.ReadWrite.All";
    /// <summary>Steht in <see cref="Ready.Missing"/>, wenn sich die Namen nicht einschalten ließen.</summary>
    public const string NamesMissing = "names";
    public const string HttpClientName = "microsoft365";
    public const string NoAnswer = "Microsoft ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal.";
    /// <summary>„Exchange Online Message Trace“. Ohne diesen Dienst im Verzeichnis lehnt Microsoft jede Nachverfolgung ab.</summary>
    public const string Trace = "8bd644d1-64a1-4d4b-ae52-2e0cbf64e373";
    private static readonly int[] Lifetimes = [730, 180];

    private sealed record Waiting(string Code, DateTimeOffset Until) { public DateTimeOffset Next { get; set; } public int Pace { get; set; } = 5; }
    private readonly ConcurrentDictionary<string, Waiting> _open = new();

    /// <summary>Allein die Liste der Berechtigungen von Microsoft Graph ist fast ein halbes Megabyte groß, Berichte über Postfächer noch mehr.</summary>
    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(100);
        client.MaxResponseContentBufferSize = 64 * 1024 * 1024;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    /// <summary>Der Administrator ist angemeldet. Lebt nur, bis die Einrichtung durch ist.</summary>
    public sealed record SignedIn(string Token, string Tenant, string Account);
    /// <param name="Name">Name der Berechtigung, z. B. „User.Read.All“.</param>
    /// <param name="Optional">Gibt es sie hier nicht oder klappt sie nicht, geht es ohne sie weiter.</param>
    public sealed record Permission(string Resource, string Name, bool Optional = false);
    /// <param name="Known">Anwendung, die Bastion hier schon angelegt hat. Sie bekommt ein neues Zertifikat und bleibt dieselbe.</param>
    /// <param name="Roles">Vorlagen der Rollen im Verzeichnis, die sie zusätzlich bekommt. Ohne Erfolg geht es ohne sie weiter.</param>
    /// <param name="Names">In den Nutzungsberichten Namen statt Platzhalter zeigen. Ohne Erfolg geht es ohne weiter.</param>
    /// <param name="Services">Dienste von Microsoft, die es im Verzeichnis geben muss. Ohne Erfolg geht es ohne sie weiter.</param>
    /// <param name="Retire">Diese Rechte und Rollen verliert sie, falls sie sie noch hat.</param>
    public sealed record Plan(string Name, string Notes, IReadOnlyList<Permission> Permissions, string? Known = null, IReadOnlyList<string>? Roles = null, bool Names = false, IReadOnlyList<string>? Retire = null, IReadOnlyList<string>? Services = null);
    /// <param name="Pfx">Zertifikat samt Schlüssel, Base64. Vor dem Speichern verschlüsseln.</param>
    /// <param name="Missing">Zusätze, die nicht geklappt haben.</param>
    public sealed record Ready(string App, string Service, string Pfx, DateTimeOffset Until, IReadOnlyList<string> Missing);

    private string LoginBase => options.Value.MicrosoftLogin.TrimEnd('/');
    private string GraphBase => options.Value.MicrosoftGraph.TrimEnd('/');

    /// <returns>Code, den der Administrator bei Microsoft eingibt, und die Adresse dafür.</returns>
    public async Task<(string Code, string Address, DateTimeOffset Until)> StartAsync(string who, bool role, CancellationToken ct, bool names = false)
    {
        var (_, answer) = await AskAsync(new(HttpMethod.Post, $"{LoginBase}/organizations/oauth2/v2.0/devicecode") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = Client, ["scope"] = $"{Scopes}{(role ? " " + RoleScope : "")}{(names ? " " + NamesScope : "")}" }) }, ct);
        var (device, code) = (Str(answer, "device_code"), Str(answer, "user_code"));
        if (device.Length == 0 || code.Length == 0) throw new MicrosoftSetupException(NoAnswer);
        var now = time.GetUtcNow();
        var until = now.AddSeconds(Math.Clamp(Number(answer, "expires_in", 900), 60, 1800));
        foreach (var old in _open.Where(o => o.Value.Until < now).ToList()) _open.TryRemove(old.Key, out _);
        _open[who] = new(device, until) { Pace = Math.Clamp(Number(answer, "interval", 5), 1, 60), Next = now };
        // Die Adresse kommt von Microsoft. Eine andere öffnet Bastion nicht.
        var address = Str(answer, "verification_uri");
        return (code, address.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(address, UriKind.Absolute, out var u) && (u.Host.EndsWith(".microsoft.com", StringComparison.Ordinal) || u.Host == "microsoft.com" || u.Host.EndsWith(".microsoftonline.com", StringComparison.Ordinal)) ? address : "https://microsoft.com/devicelogin", until);
    }

    public void Stop(string who) => _open.TryRemove(who, out _);

    /// <summary>Hat sich der Administrator schon angemeldet?</summary>
    /// <returns>null = noch nicht.</returns>
    public async Task<SignedIn?> PollAsync(string who, CancellationToken ct)
    {
        if (!_open.TryGetValue(who, out var w)) throw new MicrosoftSetupException("Diese Anmeldung läuft nicht mehr. Fang noch einmal an.");
        var now = time.GetUtcNow();
        if (w.Until <= now) { Stop(who); throw new MicrosoftSetupException("Der Code ist abgelaufen. Fang noch einmal an."); }
        if (w.Next > now) return null;
        w.Next = now.AddSeconds(w.Pace);
        var (code, answer) = await AskAsync(new(HttpMethod.Post, $"{LoginBase}/organizations/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["client_id"] = Client, ["device_code"] = w.Code }),
        }, ct);
        if (code != HttpStatusCode.OK)
        {
            switch (Str(answer, "error"))
            {
                case "authorization_pending": return null;
                case "slow_down": w.Pace += 5; return null;
            }
            Stop(who);
            throw new MicrosoftSetupException(Problem(Str(answer, "error"), Str(answer, "error_description")));
        }
        // Ein Code gilt einmal. Ab hier läuft es zu Ende, auch wenn jemand das Fenster schließt.
        if (!_open.TryRemove(who, out _)) return null;
        var (tenant, account) = Who(Str(answer, "id_token"));
        var token = Str(answer, "access_token");
        if (token.Length == 0 || !Guid.TryParse(tenant, out _)) throw new MicrosoftSetupException(NoAnswer);
        return new(token, tenant, account.Length > 0 ? account : tenant);
    }

    /// <summary>Was bei der Anmeldung schiefging, in einfachen Worten.</summary>
    internal static string Problem(string error, string text)
    {
        var number = text.StartsWith("AADSTS", StringComparison.Ordinal) ? new string([.. text.Skip(6).TakeWhile(char.IsAsciiDigit)]) : "";
        return (error, number) switch
        {
            ("expired_token" or "code_expired", _) => "Der Code ist abgelaufen. Fang noch einmal an.",
            ("authorization_declined" or "access_denied", _) or (_, "65004") => "Die Anmeldung oder die Zustimmung wurde bei Microsoft abgelehnt.",
            (_, "90094" or "65001") => "Dafür braucht es die Zustimmung eines Administrators. Melde dich mit einem Konto an, das Globaler Administrator ist.",
            (_, { Length: >= 5 } n) when n.StartsWith("53", StringComparison.Ordinal) => $"Eine Richtlinie in eurem Microsoft 365 (bedingter Zugriff) sperrt die Anmeldung mit Code (AADSTS{n}). Nimm den Weg von Hand.",
            (_, { Length: > 0 } n) => $"Microsoft lehnt die Anmeldung ab (AADSTS{n}). Geht es nicht anders, nimm den Weg von Hand.",
            _ => "Microsoft lehnt die Anmeldung ab. Geht es nicht anders, nimm den Weg von Hand.",
        };
    }

    // ---- Einrichten ----

    /// <summary>Legt die Anwendung an oder erneuert sie. <paramref name="save"/> speichert, erst danach gilt sie als fertig. Scheitert etwas, bleibt nichts Halbes zurück.</summary>
    public async Task<Ready> SetUpAsync(SignedIn admin, Plan plan, Func<Ready, Task> save)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var (ct, token) = (limit.Token, admin.Token);
        string? made = null;
        try
        {
            var (id, app) = ("", "");
            if (Guid.TryParse(plan.Known, out var known))
            {
                var (found, old) = await CallAsync(token, HttpMethod.Get, $"/v1.0/applications(appId='{known}')?$select=id,appId", null, ct);
                if (found == HttpStatusCode.OK) (id, app) = (Str(old, "id"), Str(old, "appId"));
            }
            List<string> missing = [];
            List<(Permission Permission, string Service, string Role)> roles = [];
            foreach (var group in plan.Permissions.GroupBy(p => p.Resource))
            {
                var (service, offered) = await OfferedAsync(token, group.Key, ct);
                foreach (var p in group)
                    if (offered.TryGetValue(p.Name, out var role)) roles.Add((p, service, role));
                    else if (p.Optional) missing.Add(p.Name);
                    else throw new MicrosoftSetupException($"Microsoft kennt in diesem Verzeichnis das Recht {p.Name} nicht. Geht es nicht anders, nimm den Weg von Hand.");
            }
            var access = roles.GroupBy(r => r.Permission.Resource).Select(g => new { resourceAppId = g.Key, resourceAccess = g.Select(r => new { id = r.Role, type = "Role" }).ToArray() }).ToArray();
            X509Certificate2? sign = null;
            DateTimeOffset until = default;
            foreach (var days in Lifetimes)
            {
                sign?.Dispose();
                (sign, until) = Certificate(plan.Name, days);
                var keys = new[] { new { type = "AsymmetricX509Cert", usage = "Verify", displayName = $"CN={plan.Name}", key = Convert.ToBase64String(sign.RawData) } };
                var (code, answer) = id.Length > 0
                    ? await CallAsync(token, HttpMethod.Patch, $"/v1.0/applications/{id}", new { displayName = plan.Name, notes = plan.Notes, keyCredentials = keys, requiredResourceAccess = access }, ct)
                    : await CallAsync(token, HttpMethod.Post, "/v1.0/applications", new { displayName = plan.Name, signInAudience = "AzureADMyOrg", notes = plan.Notes, requiredResourceAccess = access, keyCredentials = keys }, ct);
                if ((int)code is >= 200 and < 300)
                {
                    if (id.Length == 0) (made, id, app) = (Str(answer, "id"), Str(answer, "id"), Str(answer, "appId"));
                    break;
                }
                if (days != Lifetimes[^1] && ErrorOf(answer).Contains("LifeTime", StringComparison.OrdinalIgnoreCase)) continue;
                throw Refused(code, answer);
            }
            using (sign)
            {
                if (sign is null || app.Length == 0) throw new MicrosoftSetupException(NoAnswer);
                var service = await ServiceAsync(token, app, create: true, ct);
                foreach (var (permission, resource, role) in roles)
                {
                    var (code, answer) = await RetryAsync(() => CallAsync(token, HttpMethod.Post, $"/v1.0/servicePrincipals/{service}/appRoleAssignments", new { principalId = service, resourceId = resource, appRoleId = role }, ct), ct);
                    if ((int)code is >= 200 and < 300 || ErrorOf(answer).Contains("already exists", StringComparison.OrdinalIgnoreCase)) continue;
                    if (permission.Optional) missing.Add(permission.Name); else throw Refused(code, answer);
                }
                foreach (var template in plan.Roles ?? [])
                {
                    var (code, answer) = await RetryAsync(() => CallAsync(token, HttpMethod.Post, "/v1.0/roleManagement/directory/roleAssignments", new { principalId = service, roleDefinitionId = template, directoryScopeId = "/" }, ct), ct);
                    if ((int)code is < 200 or >= 300 && !ErrorOf(answer).Contains("exist", StringComparison.OrdinalIgnoreCase)) missing.Add(template);
                }
                foreach (var needed in plan.Services ?? [])
                    try { await ServiceAsync(token, needed, create: true, ct); }
                    catch (MicrosoftSetupException e) { logger.LogInformation("Dienst {Service} bei Microsoft nicht angelegt: {Reason}", needed, e.Message); missing.Add(needed); }
                if (made is null && plan.Retire is { Count: > 0 } retire) await RetireAsync(token, service, retire, ct);
                if (plan.Names)
                {
                    var (code, _) = await CallAsync(token, HttpMethod.Patch, "/v1.0/admin/reportSettings", new { displayConcealedNames = false }, ct);
                    if ((int)code is < 200 or >= 300) missing.Add(NamesMissing);
                }
                Ready ready = new(app, service, Convert.ToBase64String(sign.Export(X509ContentType.Pkcs12)), until, missing);
                await save(ready);
                return ready;
            }
        }
        catch (Exception e)
        {
            // Nichts Halbes zurücklassen.
            if (made is { Length: > 0 }) try { await CallAsync(token, HttpMethod.Delete, $"/v1.0/applications/{made}", null, CancellationToken.None); } catch (MicrosoftSetupException) { }
            if (e is OperationCanceledException) throw new MicrosoftSetupException(NoAnswer);
            logger.LogInformation("Microsoft 365 nicht verbunden: {Reason}", e.Message);
            throw;
        }
    }

    /// <summary>Nimmt der Anwendung Rechte und Rollen weg, die sie nicht mehr braucht.</summary>
    private async Task RetireAsync(string token, string service, IReadOnlyList<string> retire, CancellationToken ct)
    {
        Dictionary<string, HashSet<string>> old = [];
        foreach (var app in new[] { Graph, Exchange })
        {
            var (resource, offered) = await OfferedAsync(token, app, ct);
            old[resource] = [.. offered.Where(o => retire.Contains(o.Key)).Select(o => o.Value)];
        }
        var (_, given) = await CallAsync(token, HttpMethod.Get, $"/v1.0/servicePrincipals/{service}/appRoleAssignments?$top=999", null, ct);
        foreach (var g in M365Client.Items(given))
            if (old.TryGetValue(Str(g, "resourceId"), out var ids) && ids.Contains(Str(g, "appRoleId"))) await CallAsync(token, HttpMethod.Delete, $"/v1.0/servicePrincipals/{service}/appRoleAssignments/{Uri.EscapeDataString(Str(g, "id"))}", null, ct);
        var (_, roles) = await CallAsync(token, HttpMethod.Get, $"/v1.0/roleManagement/directory/roleAssignments?$filter=principalId eq '{service}'", null, ct);
        foreach (var r in M365Client.Items(roles))
            if (retire.Contains(Str(r, "roleDefinitionId"))) await CallAsync(token, HttpMethod.Delete, $"/v1.0/roleManagement/directory/roleAssignments/{Uri.EscapeDataString(Str(r, "id"))}", null, ct);
    }

    /// <summary>Welche Berechtigungen eine Anwendung von Microsoft anbietet, Name und Kennung.</summary>
    private async Task<(string Service, Dictionary<string, string> Roles)> OfferedAsync(string token, string app, CancellationToken ct)
    {
        var (code, answer) = await CallAsync(token, HttpMethod.Get, $"/v1.0/servicePrincipals(appId='{app}')?$select=id,appRoles", null, ct);
        if (code == HttpStatusCode.NotFound) return ("", []);
        if (Str(answer, "id") is not { Length: > 0 } id) throw Refused(code, answer);
        Dictionary<string, string> roles = [];
        if (answer.TryGetProperty("appRoles", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var r in list.EnumerateArray()) if (Str(r, "value") is { Length: > 0 } name && Str(r, "id") is { Length: > 0 } role) roles[name] = role;
        return (id, roles);
    }

    private async Task<string> ServiceAsync(string token, string app, bool create, CancellationToken ct)
    {
        var (code, answer) = await CallAsync(token, HttpMethod.Get, $"/v1.0/servicePrincipals(appId='{app}')?$select=id", null, ct);
        if (code == HttpStatusCode.NotFound && create) (code, answer) = await RetryAsync(() => CallAsync(token, HttpMethod.Post, "/v1.0/servicePrincipals", new { appId = app }, ct), ct);
        return (int)code is >= 200 and < 300 && Str(answer, "id") is { Length: > 0 } id ? id : throw Refused(code, answer);
    }

    /// <summary>Was gerade angelegt wurde, kennt Microsoft nicht sofort überall.</summary>
    private async Task<(HttpStatusCode, JsonElement)> RetryAsync(Func<Task<(HttpStatusCode Code, JsonElement Answer)>> ask, CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            var (code, answer) = await ask();
            if (i >= 8 || code is not (HttpStatusCode.NotFound or HttpStatusCode.BadRequest) || ErrorOf(answer).Contains("already exists", StringComparison.OrdinalIgnoreCase)) return (code, answer);
            await Task.Delay(TimeSpan.FromSeconds(3), time, ct);
        }
    }

    private (X509Certificate2 Certificate, DateTimeOffset Until) Certificate(string name, int days)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var now = time.GetUtcNow();
        return (request.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(days - 1)), now.AddDays(days - 1));
    }

    private static string ErrorOf(JsonElement answer) => answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var e) ? $"{Str(e, "code")} {Str(e, "message")}" : "";

    private static MicrosoftSetupException Refused(HttpStatusCode code, JsonElement answer)
    {
        var error = ErrorOf(answer);
        return new(code == HttpStatusCode.Forbidden || error.Contains("Authorization_RequestDenied", StringComparison.Ordinal) ? "Dein Konto darf bei Microsoft keine Anwendung anlegen und freigeben. Melde dich mit einem Konto an, das Globaler Administrator ist."
            : error.Contains("AsPerAppPolicy", StringComparison.Ordinal) ? "Eine Vorgabe in eurem Microsoft 365 erlaubt für Anwendungen kein solches Zertifikat. Nimm den Weg von Hand."
            : (int)code >= 500 || code == HttpStatusCode.TooManyRequests ? NoAnswer : $"Microsoft hat das Einrichten nicht angenommen ({(int)code}). Geht es nicht anders, nimm den Weg von Hand.");
    }

    private Task<(HttpStatusCode, JsonElement)> CallAsync(string token, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, GraphBase + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return AskAsync(request, ct);
    }

    private async Task<(HttpStatusCode, JsonElement)> AskAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
            try
            {
                using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0) return (response.StatusCode, default);
                using var doc = JsonDocument.Parse(bytes);
                return (response.StatusCode, doc.RootElement.Clone());
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new MicrosoftSetupException(NoAnswer); }
    }

    /// <summary>Verzeichnis und Name aus dem Ausweis. Er kommt über die eigene Verbindung direkt von Microsoft.</summary>
    private static (string Tenant, string Account) Who(string token)
    {
        try
        {
            var part = token.Split('.') is { Length: 3 } p ? p[1] : "";
            using var doc = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(part));
            return (Str(doc.RootElement, "tid"), Str(doc.RootElement, "preferred_username"));
        }
        catch (Exception e) when (e is JsonException or FormatException) { return ("", ""); }
    }

    private static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static int Number(JsonElement e, string name, int or) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) || v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out n)) ? n : or;
}
