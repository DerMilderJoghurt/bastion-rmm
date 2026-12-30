using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Notifications;

/// <summary>Das ging nicht, mit dem Grund für den Benutzer.</summary>
public sealed class GraphConnectException(string message) : Exception(message);

/// <summary>
/// Richtet Microsoft 365 über die Anmeldung eines Administrators ein (ab 0.113.0): Er gibt bei Microsoft einen Code ein, danach legt Bastion in seinem Verzeichnis selbst die Anwendung an.
/// Sie meldet sich mit einem Zertifikat an, dessen Schlüssel Bastion nie verlässt. Die Anmeldung des Administrators wird nur dafür benutzt und nirgends gespeichert.
/// </summary>
public sealed class GraphConnect(IHttpClientFactory http, Notifier notifier, IOptions<BastionOptions> options, TimeProvider time, ILogger<GraphConnect> logger)
{
    /// <summary>„Microsoft Graph Command Line Tools“, die öffentliche App von Microsoft für die Verwaltung. Sie steht in jedem Verzeichnis bereit und kennt die Anmeldung mit Code.</summary>
    public const string Client = "14d82eec-204b-4c2f-b7e8-296a70dab67e";
    /// <summary>Microsoft Graph und seine Anwendungsberechtigungen haben überall dieselbe Kennung.</summary>
    private const string GraphApp = "00000003-0000-0000-c000-000000000000", MailSend = "b633e1c5-b582-4048-a93e-9f11b44c7e96", MailRead = "810c84a8-4a9e-49e6-bf7d-12d183f40d01";
    private const string Scopes = "openid profile https://graph.microsoft.com/Application.ReadWrite.All https://graph.microsoft.com/AppRoleAssignment.ReadWrite.All";
    public const string AppName = "Bastion RMM", NoAnswer = "Microsoft ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal.";
    private static readonly int[] Lifetimes = [730, 180];

    private sealed record Waiting(string Code, bool Read, DateTimeOffset Until) { public DateTimeOffset Next { get; set; } public int Pace { get; set; } = 5; }
    private readonly ConcurrentDictionary<Guid, Waiting> _open = new();

    private string Login => options.Value.MicrosoftLogin.TrimEnd('/');
    private string Graph => options.Value.MicrosoftGraph.TrimEnd('/');

    /// <returns>Code, den der Administrator bei Microsoft eingibt, und die Adresse dafür.</returns>
    public async Task<(string Code, string Address, DateTimeOffset Until)> StartAsync(Guid user, bool read, CancellationToken ct)
    {
        var (_, answer) = await AskAsync(new(HttpMethod.Post, $"{Login}/organizations/oauth2/v2.0/devicecode") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = Client, ["scope"] = Scopes }) }, ct);
        var (device, code) = (Str(answer, "device_code"), Str(answer, "user_code"));
        if (device.Length == 0 || code.Length == 0) throw new GraphConnectException(NoAnswer);
        var now = time.GetUtcNow();
        var until = now.AddSeconds(Math.Clamp(Number(answer, "expires_in", 900), 60, 1800));
        foreach (var old in _open.Where(o => o.Value.Until < now).ToList()) _open.TryRemove(old.Key, out _);
        _open[user] = new(device, read, until) { Pace = Math.Clamp(Number(answer, "interval", 5), 1, 60), Next = now };
        // Die Adresse kommt von Microsoft. Eine andere öffnet Bastion nicht.
        var address = Str(answer, "verification_uri");
        return (code, address.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(address, UriKind.Absolute, out var u) && (u.Host.EndsWith(".microsoft.com", StringComparison.Ordinal) || u.Host == "microsoft.com" || u.Host.EndsWith(".microsoftonline.com", StringComparison.Ordinal)) ? address : "https://microsoft.com/devicelogin", until);
    }

    public void Stop(Guid user) => _open.TryRemove(user, out _);

    /// <summary>Hat sich der Administrator schon angemeldet? Wenn ja, richtet Bastion alles ein und speichert es.</summary>
    /// <returns>null = noch nicht, sonst das Konto des Administrators.</returns>
    public async Task<string?> PollAsync(Guid user, BastionDbContext db, CancellationToken ct)
    {
        if (!_open.TryGetValue(user, out var w)) throw new GraphConnectException("Diese Anmeldung läuft nicht mehr. Fang noch einmal an.");
        var now = time.GetUtcNow();
        if (w.Until <= now) { Stop(user); throw new GraphConnectException("Der Code ist abgelaufen. Fang noch einmal an."); }
        if (w.Next > now) return null;
        w.Next = now.AddSeconds(w.Pace);
        var (code, answer) = await AskAsync(new(HttpMethod.Post, $"{Login}/organizations/oauth2/v2.0/token")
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
            Stop(user);
            throw new GraphConnectException(Problem(Str(answer, "error"), Str(answer, "error_description")));
        }
        // Ein Code gilt einmal. Ab hier läuft es zu Ende, auch wenn jemand das Fenster schließt.
        if (!_open.TryRemove(user, out _)) return null;
        var (tenant, account) = Who(Str(answer, "id_token"));
        var token = Str(answer, "access_token");
        if (token.Length == 0 || !Guid.TryParse(tenant, out _)) throw new GraphConnectException(NoAnswer);
        await SetUpAsync(token, tenant, w.Read, db);
        return account.Length > 0 ? account : tenant;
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

    private async Task SetUpAsync(string token, string tenant, bool read, BastionDbContext db)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = limit.Token;
        var old = notifier.Settings;
        string? made = null;
        try
        {
            // Eine App, die Bastion hier schon angelegt hat, bekommt ein neues Zertifikat und bleibt dieselbe. Eine von Hand angelegte bleibt unberührt.
            var (id, app) = ("", "");
            if (old.GraphObject.Length > 0 && tenant.Equals(old.GraphTenant, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(old.GraphApp, out _))
            {
                var (found, known) = await CallAsync(token, HttpMethod.Get, $"/v1.0/applications(appId='{old.GraphApp}')?$select=id,appId", null, ct);
                if (found == HttpStatusCode.OK) (id, app) = (Str(known, "id"), Str(known, "appId"));
            }
            var roles = read ? new[] { MailSend, MailRead } : [MailSend];
            var access = new[] { new { resourceAppId = GraphApp, resourceAccess = roles.Select(r => new { id = r, type = "Role" }).ToArray() } };
            X509Certificate2? sign = null;
            DateTimeOffset until = default;
            foreach (var days in Lifetimes)
            {
                sign?.Dispose();
                (sign, until) = Certificate(days);
                var keys = new[] { new { type = "AsymmetricX509Cert", usage = "Verify", displayName = $"CN={AppName}", key = Convert.ToBase64String(sign.RawData) } };
                var (code, answer) = id.Length > 0
                    ? await CallAsync(token, HttpMethod.Patch, $"/v1.0/applications/{id}", new { keyCredentials = keys, requiredResourceAccess = access }, ct)
                    : await CallAsync(token, HttpMethod.Post, "/v1.0/applications", new { displayName = AppName, signInAudience = "AzureADMyOrg", notes = "Von Bastion RMM angelegt, sendet Benachrichtigungen.", requiredResourceAccess = access, keyCredentials = keys }, ct);
                if ((int)code is >= 200 and < 300)
                {
                    if (id.Length == 0) (made, id, app) = (Str(answer, "id"), Str(answer, "id"), Str(answer, "appId"));
                    break;
                }
                if (days != Lifetimes[^1] && ErrorOf(answer).Contains("LifeTime", StringComparison.OrdinalIgnoreCase)) continue;
                throw Refused(code, answer);
            }
            if (sign is null || app.Length == 0) throw new GraphConnectException(NoAnswer);
            var service = await ServiceAsync(token, app, create: true, ct);
            var graph = await ServiceAsync(token, GraphApp, create: false, ct);
            foreach (var role in roles)
            {
                var (code, answer) = await RetryAsync(() => CallAsync(token, HttpMethod.Post, $"/v1.0/servicePrincipals/{service}/appRoleAssignments", new { principalId = service, resourceId = graph, appRoleId = role }, ct), ct);
                if ((int)code is < 200 or >= 300 && !Text(answer).Contains("already exists", StringComparison.OrdinalIgnoreCase)) throw Refused(code, answer);
            }
            using (sign)
            {
                var secret = notifier.Seal(Notifier.CertificateMark + Convert.ToBase64String(sign.Export(X509ContentType.Pkcs12)));
                await notifier.SaveAsync(db, notifier.Settings with { GraphTenant = tenant, GraphApp = app, GraphSecret = secret, GraphObject = service, GraphUntil = DateOnly.FromDateTime(until.UtcDateTime) }, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is GraphConnectException or OperationCanceledException)
        {
            // Nichts Halbes zurücklassen.
            if (made is { Length: > 0 }) try { await CallAsync(token, HttpMethod.Delete, $"/v1.0/applications/{made}", null, CancellationToken.None); } catch (GraphConnectException) { }
            if (e is OperationCanceledException) throw new GraphConnectException(NoAnswer);
            logger.LogInformation("Microsoft 365 nicht verbunden: {Reason}", e.Message);
            throw;
        }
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
            if (i >= 8 || code is not (HttpStatusCode.NotFound or HttpStatusCode.BadRequest) || Text(answer).Contains("already exists", StringComparison.OrdinalIgnoreCase)) return (code, answer);
            await Task.Delay(TimeSpan.FromSeconds(3), time, ct);
        }
    }

    private (X509Certificate2 Certificate, DateTimeOffset Until) Certificate(int days)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={AppName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var now = time.GetUtcNow();
        return (request.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(days - 1)), now.AddDays(days - 1));
    }

    private static string ErrorOf(JsonElement answer) => answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var e) ? $"{Str(e, "code")} {Str(e, "message")}" : "";
    private static string Text(JsonElement answer) => ErrorOf(answer);

    private static GraphConnectException Refused(HttpStatusCode code, JsonElement answer)
    {
        var error = ErrorOf(answer);
        return new(code == HttpStatusCode.Forbidden || error.Contains("Authorization_RequestDenied", StringComparison.Ordinal) ? "Dein Konto darf bei Microsoft keine Anwendung anlegen und freigeben. Melde dich mit einem Konto an, das Globaler Administrator ist."
            : error.Contains("AsPerAppPolicy", StringComparison.Ordinal) ? "Eine Vorgabe in eurem Microsoft 365 erlaubt für Anwendungen kein solches Zertifikat. Nimm den Weg von Hand."
            : (int)code >= 500 || code == HttpStatusCode.TooManyRequests ? NoAnswer : $"Microsoft hat das Einrichten nicht angenommen ({(int)code}). Geht es nicht anders, nimm den Weg von Hand.");
    }

    private Task<(HttpStatusCode, JsonElement)> CallAsync(string token, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, Graph + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return AskAsync(request, ct);
    }

    private async Task<(HttpStatusCode, JsonElement)> AskAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
            try
            {
                using var response = await http.CreateClient(Notifier.HttpClientName).SendAsync(request, ct);
                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0) return (response.StatusCode, default);
                using var doc = JsonDocument.Parse(bytes);
                return (response.StatusCode, doc.RootElement.Clone());
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new GraphConnectException(NoAnswer); }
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
