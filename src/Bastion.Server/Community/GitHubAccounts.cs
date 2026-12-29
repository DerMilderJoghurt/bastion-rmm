using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Library;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Community;

/// <summary>Anmeldung, die gerade auf GitHub bestätigt wird.</summary>
/// <param name="Code">Diesen Code gibt der Benutzer auf GitHub ein.</param>
public sealed record GitHubSignIn(string Code, string Address, DateTimeOffset ExpiresUtc);

/// <summary>
/// Verbindet Bastion mit GitHub, damit Einträge unter einem Konto geteilt werden (ab 0.111.0). Der Benutzer meldet sich auf GitHub selbst an und gibt dort nur einen Code ein.
/// Bastion kennt weder sein Kennwort noch ein Geheimnis der App. Die Token liegen verschlüsselt in der Datenbank und stehen in keinem Protokoll und in keiner Antwort.
/// </summary>
public sealed class GitHubAccounts(BastionDbContext db, IHttpClientFactory http, IDataProtectionProvider dataProtection, IOptions<BastionOptions> options, CommunitySettings settings, AuditLog audit, DemoMode demo, TimeProvider time)
{
    public const string HttpClientName = "community";
    public const string Reconnect = "Die Verbindung zu GitHub ist abgelaufen oder wurde dort getrennt. Bitte neu verbinden.";
    private static readonly ConcurrentDictionary<(Guid By, bool Own), Pending> Waiting = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Busy = new();
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.Community.GitHub.v1");
    private sealed class Pending { public required string Device; public required DateTimeOffset Expires; public required int Interval; public DateTimeOffset Next; }

    private string Web => options.Value.GitHubWeb.TrimEnd('/');
    private string Api => options.Value.AgentSourceApi.TrimEnd('/');
    public bool Possible => options.Value.CommunityApp.Length > 0;

    // ---- Verbinden ----

    /// <param name="own">true = das Konto des Benutzers, false = das Konto dieses Bastion.</param>
    public async Task<GitHubSignIn> StartAsync(Guid by, bool own, CancellationToken ct)
    {
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        if (!Possible) throw new ShareException("Für dieses Bastion ist keine GitHub-App eingetragen. Teilen geht dann nur als Datei.");
        if (own && !settings.OwnAccounts) throw new ShareException("Eigene GitHub-Konten sind in den Einstellungen ausgeschaltet.");
        var answer = await PostAsync("/login/device/code", new() { ["client_id"] = options.Value.CommunityApp }, ct);
        if (Text(answer, "device_code") is not { Length: > 0 } device) throw new ShareException("GitHub hat keinen Code geschickt. Versuche es in ein paar Minuten noch einmal.");
        var (now, seconds) = (time.GetUtcNow(), Number(answer, "expires_in", 900));
        var interval = Math.Clamp(Number(answer, "interval", 5), 1, 60);
        Waiting[(by, own)] = new() { Device = device, Expires = now.AddSeconds(seconds), Interval = interval, Next = now.AddSeconds(interval) };
        // Nur diese eine Seite, egal was in der Antwort steht.
        return new(Text(answer, "user_code"), Web + "/login/device", now.AddSeconds(seconds));
    }

    /// <summary>Fragt nach, ob der Code schon bestätigt ist.</summary>
    /// <returns>null = noch nicht.</returns>
    public async Task<GitHubAccountEntity?> PollAsync(Guid by, bool own, CancellationToken ct)
    {
        if (!Waiting.TryGetValue((by, own), out var p)) throw new ShareException("Bitte noch einmal von vorn beginnen.");
        var now = time.GetUtcNow();
        if (now >= p.Expires) { Waiting.TryRemove((by, own), out _); throw new ShareException("Der Code ist abgelaufen. Bitte noch einmal von vorn beginnen."); }
        if (now < p.Next) return null;
        p.Next = now.AddSeconds(p.Interval);
        var answer = await PostAsync("/login/oauth/access_token", new() { ["client_id"] = options.Value.CommunityApp, ["device_code"] = p.Device, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code" }, ct);
        switch (Text(answer, "error"))
        {
            case "": break;
            case "authorization_pending": return null;
            case "slow_down": p.Interval = Math.Clamp(Number(answer, "interval", p.Interval + 5), p.Interval, 60); p.Next = now.AddSeconds(p.Interval); return null;
            case "access_denied": Waiting.TryRemove((by, own), out _); throw new ShareException("Auf GitHub wurde abgelehnt.");
            case "expired_token": Waiting.TryRemove((by, own), out _); throw new ShareException("Der Code ist abgelaufen. Bitte noch einmal von vorn beginnen.");
            default: Waiting.TryRemove((by, own), out _); throw new ShareException("GitHub hat die Anmeldung nicht angenommen. Versuche es später noch einmal.");
        }
        Waiting.TryRemove((by, own), out _);
        if (own && !settings.OwnAccounts) throw new ShareException("Eigene GitHub-Konten sind in den Einstellungen ausgeschaltet.");
        var token = Text(answer, "access_token");
        if (token.Length == 0) throw new ShareException("GitHub hat die Anmeldung nicht angenommen. Versuche es später noch einmal.");
        var me = await SendAsync(HttpMethod.Get, "/user", token, null, ct);
        Guid? user = own ? by : null;
        var row = await db.GitHubAccounts.FirstOrDefaultAsync(a => a.UserId == user, ct);
        if (row is null) db.GitHubAccounts.Add(row = new() { Id = Guid.CreateVersion7(), UserId = user });
        (row.GitHubId, row.Login, row.ConnectedUtc, row.ConnectedBy, row.Problem) = (me.GetProperty("id").GetInt64(), Text(me, "login"), now, audit.Actor.Length > 64 ? audit.Actor[..64] : audit.Actor, null);
        Keep(row, answer, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("community.connect", null, own ? $"Eigenes GitHub-Konto {row.Login} verbunden" : $"GitHub-Konto {row.Login} für dieses Bastion verbunden", ct);
        return row;
    }

    private void Keep(GitHubAccountEntity row, JsonElement answer, DateTimeOffset now)
    {
        row.AccessToken = _protector.Protect(Text(answer, "access_token"));
        row.ExpiresUtc = Number(answer, "expires_in", 0) is > 0 and var s ? now.AddSeconds(s) : null;
        if (Text(answer, "refresh_token") is { Length: > 0 } refresh) (row.RefreshToken, row.RefreshExpiresUtc) = (_protector.Protect(refresh), Number(answer, "refresh_token_expires_in", 0) is > 0 and var r ? now.AddSeconds(r) : null);
    }

    /// <summary>Löscht die Token hier. Auf GitHub bleibt die App in der Liste, bis man sie dort entfernt.</summary>
    public async Task<bool> DisconnectAsync(Guid? user, CancellationToken ct)
    {
        if (await db.GitHubAccounts.FirstOrDefaultAsync(a => a.UserId == user, ct) is not { } row) return false;
        db.GitHubAccounts.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("community.disconnect", null, user is null ? $"GitHub-Konto {row.Login} dieses Bastion getrennt" : $"Eigenes GitHub-Konto {row.Login} getrennt", ct);
        return true;
    }

    // ---- Benutzen ----

    /// <summary>Mit diesem Konto geht etwas von diesem Benutzer hinaus: mit seinem eigenen, sonst mit dem dieses Bastion.</summary>
    public async Task<GitHubAccountEntity?> ForAsync(Guid? user, EffectiveAccess access, CancellationToken ct)
        => (user is not null && settings.OwnAccounts && access.HasGlobal(Permissions.CommunityAccount) ? await db.GitHubAccounts.FirstOrDefaultAsync(a => a.UserId == user, ct) : null) ?? await db.GitHubAccounts.FirstOrDefaultAsync(a => a.UserId == null, ct);

    /// <summary>Gültiger Token. Läuft er bald ab, holt Bastion vorher einen neuen.</summary>
    private async Task<string> TokenAsync(GitHubAccountEntity account, CancellationToken ct)
    {
        var gate = Busy.GetOrAdd(account.Id, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await db.Entry(account).ReloadAsync(ct);
            if (db.Entry(account).State == EntityState.Detached) throw new ShareException(Reconnect);
            if (account.Problem is not null) throw new ShareException(Reconnect);
            var now = time.GetUtcNow();
            try
            {
                if (account.ExpiresUtc is not { } until || until > now.AddMinutes(5)) return _protector.Unprotect(account.AccessToken);
                if (account.RefreshToken is null || account.RefreshExpiresUtc <= now) return await LostAsync(account, ct);
                var answer = await PostAsync("/login/oauth/access_token", new() { ["client_id"] = options.Value.CommunityApp, ["grant_type"] = "refresh_token", ["refresh_token"] = _protector.Unprotect(account.RefreshToken) }, ct);
                if (Text(answer, "access_token").Length == 0) return await LostAsync(account, ct);
                Keep(account, answer, now);
                // Der alte Token zum Erneuern gilt nicht mehr, deshalb darf hier nichts mehr abbrechen.
                await db.SaveChangesAsync(CancellationToken.None);
                return Text(answer, "access_token");
            }
            catch (CryptographicException) { return await LostAsync(account, ct); }
        }
        finally { gate.Release(); }
    }

    private async Task<string> LostAsync(GitHubAccountEntity account, CancellationToken ct)
    {
        account.Problem = "expired";
        await db.SaveChangesAsync(ct);
        throw new ShareException(Reconnect);
    }

    /// <summary>Fragt GitHub im Namen des Kontos.</summary>
    public async Task<JsonElement> CallAsync(GitHubAccountEntity account, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        var token = await TokenAsync(account, ct);
        try { return await SendAsync(method, path, token, body, ct); }
        catch (UnauthorizedAccessException) { await LostAsync(account, ct); throw; }
    }

    /// <summary>Löscht ein Issue ganz. Das kann GitHub nur über GraphQL und erlaubt es nur dem Besitzer des Repositorys.</summary>
    /// <returns>false = GitHub lässt es mit diesem Konto nicht zu.</returns>
    public async Task<bool> DeleteIssueAsync(GitHubAccountEntity account, string issue, CancellationToken ct)
    {
        var node = Text(await CallAsync(account, HttpMethod.Get, issue, null, ct), "node_id");
        if (node.Length == 0) return false;
        var answer = await CallAsync(account, HttpMethod.Post, "/graphql", new { query = "mutation($id:ID!){deleteIssue(input:{issueId:$id}){repository{id}}}", variables = new { id = node } }, ct);
        return answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("deleteIssue", out var done) && done.ValueKind == JsonValueKind.Object;
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, string token, object? body, CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(method, Api + path);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (response.IsSuccessStatusCode)
            {
                if (bytes.Length == 0) return default;
                using var doc = JsonDocument.Parse(bytes);
                return doc.RootElement.Clone();
            }
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new UnauthorizedAccessException(),
                HttpStatusCode.TooManyRequests => new ShareException("GitHub nimmt gerade nichts mehr an. Versuche es in ein paar Minuten noch einmal."),
                HttpStatusCode.Forbidden when response.Headers.Contains("Retry-After") || response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.Contains("0") => new ShareException("GitHub nimmt gerade nichts mehr an. Versuche es in ein paar Minuten noch einmal."),
                HttpStatusCode.NotFound => new ShareGoneException("GitHub lässt das mit diesem Konto nicht zu. Ist die App „Bastion RMM Community“ dort noch erlaubt?"),
                HttpStatusCode.Forbidden => new ShareException("GitHub lässt das mit diesem Konto nicht zu. Ist die App „Bastion RMM Community“ dort noch erlaubt?"),
                HttpStatusCode.Gone => new ShareGoneException("Diesen Eintrag gibt es auf GitHub nicht mehr."),
                HttpStatusCode.UnprocessableEntity => new ShareException("GitHub hat den Eintrag nicht angenommen."),
                _ => new ShareException("GitHub ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal."),
            };
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new ShareException("GitHub ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal."); }
    }

    private async Task<JsonElement> PostAsync(string path, Dictionary<string, string> form, CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, Web + path) { Content = new FormUrlEncodedContent(form) };
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await client.SendAsync(request, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return doc.RootElement.Clone();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new ShareException("GitHub ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal."); }
    }

    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static int Number(JsonElement e, string name, int fallback) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) || v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out n)) ? n : fallback;

    public static void Register(IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, client => { AgentSource.Configure(client); client.Timeout = TimeSpan.FromSeconds(60); client.MaxResponseContentBufferSize = 40_000_000; })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["Authorization"]);
        services.AddScoped<GitHubAccounts>();
    }
}
