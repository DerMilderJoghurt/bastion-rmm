using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Microsoft365;

/// <summary>Microsoft lehnt eine Abfrage ab.</summary>
/// <param name="code">Kürzel von Microsoft, z. B. „Authorization_RequestDenied“.</param>
public sealed class M365Exception(string message, HttpStatusCode status = 0, string code = "", string detail = "") : Exception(message)
{
    public HttpStatusCode Status => status;
    public string Code => code;
    /// <summary>Dem Verzeichnis fehlt die Lizenz dafür, z. B. Entra ID P1.</summary>
    public bool License => status == HttpStatusCode.Forbidden && (code.Contains("NonPremium", StringComparison.OrdinalIgnoreCase) || Says("premium") || Says("license") || Says("subscription")) || Says("tenant is not licensed") || Says("not applicable to target tenant");
    public bool Forbidden => status == HttpStatusCode.Forbidden;
    /// <summary>Was Microsoft selbst dazu sagt, meist auf Englisch.</summary>
    public string Detail => detail;
    /// <summary>Die Anmeldung selbst geht nicht, dann braucht es keinen weiteren Versuch.</summary>
    public bool SignIn { get; init; }
    private bool Says(string word) => detail.Contains(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Spricht mit Microsoft Graph und Exchange Online als die Anwendung eines verbundenen Microsoft 365. Geändert wird nur über <see cref="ChangeAsync"/> und <see cref="ExchangeChangeAsync"/>, und die verlangen, dass „Verwalten“ hier eingeschaltet ist.</summary>
public sealed class M365Client(IHttpClientFactory http, IDataProtectionProvider protection, IOptions<BastionOptions> options, TimeProvider time)
{
    private const int BatchSize = 20, Tries = 4;
    private const string GraphScope = "https://graph.microsoft.com/.default";
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<(Guid Tenant, string Scope), (string Secret, string Token, DateTimeOffset Until, HashSet<string>? Roles)> _tokens = new();
    private IDataProtector Protector => protection.CreateProtector("Bastion.Microsoft365.v1");

    public string Seal(string secret) => Protector.Protect(secret);

    private string Open(string stored)
    {
        try { return Protector.Unprotect(stored); }
        catch (CryptographicException) { throw new M365Exception("Die gespeicherte Anmeldung ist nicht mehr lesbar. Verbinde dieses Microsoft 365 neu.") { SignIn = true }; }
    }

    private string GraphBase => options.Value.MicrosoftGraph.TrimEnd('/');
    private string ExchangeBase => options.Value.MicrosoftExchange.TrimEnd('/');

    public void Forget(Guid tenant) { foreach (var key in _tokens.Keys.Where(k => k.Tenant == tenant).ToList()) _tokens.TryRemove(key, out _); }

    // ---- Anmeldung ----

    public async Task<string> TokenAsync(M365TenantEntity t, bool exchange, CancellationToken ct)
    {
        var scope = exchange ? "https://outlook.office365.com/.default" : GraphScope;
        if (_tokens.TryGetValue((t.Id, scope), out var known) && known.Secret == t.Secret && known.Until > time.GetUtcNow()) return known.Token;
        var secret = Open(t.Secret);
        var address = $"{options.Value.MicrosoftLogin.TrimEnd('/')}/{Uri.EscapeDataString(t.Directory)}/oauth2/v2.0/token";
        Dictionary<string, string> form = new() { ["client_id"] = t.App, ["scope"] = scope, ["grant_type"] = "client_credentials" };
        if (secret.StartsWith(Notifier.CertificateMark, StringComparison.Ordinal)) (form["client_assertion_type"], form["client_assertion"]) = ("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", Notifier.Assertion(secret[Notifier.CertificateMark.Length..], t.App, address, time.GetUtcNow()));
        else form["client_secret"] = secret;
        var (_, answer, _) = await SendAsync(() => new(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(form) }, ct, fail: false);
        if (Str(answer, "access_token") is not { Length: > 0 } token) throw new M365Exception(SignInProblem(Str(answer, "error_description"))) { SignIn = true };
        var seconds = answer.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var n) ? n : 3600;
        _tokens[(t.Id, scope)] = (t.Secret, token, time.GetUtcNow().AddSeconds(Math.Max(0, seconds - 300)), Roles(token));
        return token;
    }

    /// <summary>
    /// Fehlt dieses Recht der Anwendung noch? Frisch vergebene Rechte kommen bei Microsoft erst nach und nach an, und ein Token kennt nur die, die es beim Ausstellen gab.
    /// false auch dann, wenn sich das Token nicht lesen lässt.
    /// </summary>
    public bool Lacks(Guid tenant, string right) => _tokens.TryGetValue((tenant, GraphScope), out var known) && known.Roles is { } roles && !roles.Contains(right);

    /// <summary>Wartet nach dem Verbinden höchstens eine Minute, bis alle Rechte angekommen sind. Was dann noch fehlt, liest Bastion später nach.</summary>
    public async Task SettleAsync(M365TenantEntity t, IReadOnlyCollection<string> rights, CancellationToken ct)
    {
        for (var i = 0; i < 6; i++)
        {
            await TokenAsync(t, false, ct);
            if (!rights.Any(r => Lacks(t.Id, r))) return;
            await Task.Delay(TimeSpan.FromSeconds(10), time, ct);
            Forget(t.Id);
        }
    }

    /// <summary>Die Rechte, die im Token stehen. null = nicht lesbar.</summary>
    internal static HashSet<string>? Roles(string token)
    {
        if (token.Split('.') is not [_, var body, _]) return null;
        try
        {
            using var doc = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(body));
            return doc.RootElement.ValueKind != JsonValueKind.Object ? null : [.. Items(doc.RootElement, "roles").Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!)];
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    /// <summary>Warum die Anmeldung nicht geht, in einfachen Worten und mit Abhilfe.</summary>
    internal static string SignInProblem(string text)
    {
        var number = text.StartsWith("AADSTS", StringComparison.Ordinal) ? new string([.. text.Skip(6).TakeWhile(char.IsAsciiDigit)]) : "";
        return number switch
        {
            "700016" => "Die Anwendung gibt es in diesem Microsoft 365 nicht oder nicht mehr. Prüfe die Anwendungs-ID oder verbinde es neu.",
            "7000222" or "7000215" => "Das Geheimnis der Anwendung ist abgelaufen oder falsch. Verbinde dieses Microsoft 365 neu.",
            "700027" or "700024" => "Das Zertifikat der Anwendung ist abgelaufen oder wurde bei Microsoft entfernt. Verbinde dieses Microsoft 365 neu.",
            "90002" => "Dieses Verzeichnis gibt es bei Microsoft nicht (mehr).",
            "7000112" => "Die Anwendung ist bei Microsoft ausgeschaltet. Schalte sie unter Entra › Unternehmensanwendungen wieder ein.",
            { Length: > 0 } => $"Microsoft lehnt die Anmeldung ab (AADSTS{number}). Hilft Warten nicht, verbinde dieses Microsoft 365 neu.",
            _ => MicrosoftSetup.NoAnswer,
        };
    }

    // ---- Abfragen ----

    public async Task<JsonElement> GetAsync(M365TenantEntity t, string path, CancellationToken ct, bool eventual = false) => (await GraphAsync(t, GraphBase + path, eventual, ct)).Answer;

    private async Task<(HttpStatusCode Status, JsonElement Answer, HttpResponseHeaders? Headers)> GraphAsync(M365TenantEntity t, string address, bool eventual, CancellationToken ct)
    {
        var token = await TokenAsync(t, false, ct);
        return await SendAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (eventual) request.Headers.Add("ConsistencyLevel", "eventual");
            return request;
        }, ct);
    }

    /// <summary>Alle Einträge einer Liste, auch wenn Microsoft sie auf mehrere Seiten verteilt.</summary>
    public async IAsyncEnumerable<JsonElement> ListAsync(M365TenantEntity t, string path, [EnumeratorCancellation] CancellationToken ct, int most = 50_000, bool eventual = false)
    {
        var next = GraphBase + path;
        for (var n = 0; next.Length > 0 && n < most;)
        {
            var (_, answer, _) = await GraphAsync(t, next, eventual, ct);
            foreach (var item in Items(answer)) { if (n++ >= most) yield break; yield return item; }
            next = Next(answer, GraphBase);
        }
    }

    public async Task<List<T>> AllAsync<T>(M365TenantEntity t, string path, Func<JsonElement, T> read, CancellationToken ct, int most = 50_000, bool eventual = false)
    {
        List<T> list = [];
        await foreach (var item in ListAsync(t, path, ct, most, eventual)) list.Add(read(item));
        return list;
    }

    /// <summary>Viele kleine Abfragen, je zwanzig auf einmal. Was nicht ging, hat einen anderen Status als 200.</summary>
    /// <returns>Je Adresse die Antwort in derselben Reihenfolge.</returns>
    public async Task<(int Status, JsonElement Body)[]> BatchAsync(M365TenantEntity t, IReadOnlyList<string> paths, CancellationToken ct, bool eventual = false)
    {
        var results = new (int Status, JsonElement Body)[paths.Count];
        var open = Enumerable.Range(0, paths.Count).ToList();
        for (var round = 0; round < Tries && open.Count > 0; round++)
        {
            List<int> again = [];
            var wait = TimeSpan.Zero;
            foreach (var part in open.Chunk(BatchSize))
            {
                var token = await TokenAsync(t, false, ct);
                var body = JsonSerializer.Serialize(new { requests = part.Select(i => new { id = i.ToString(CultureInfo.InvariantCulture), method = "GET", url = paths[i], headers = eventual ? new Dictionary<string, string> { ["ConsistencyLevel"] = "eventual" } : null }) }, Lean);
                var (_, answer, _) = await SendAsync(() =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Post, $"{GraphBase}/v1.0/$batch") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    return request;
                }, ct);
                foreach (var r in Items(answer, "responses"))
                {
                    if (!int.TryParse(Str(r, "id"), out var i) || i < 0 || i >= results.Length) continue;
                    var status = r.TryGetProperty("status", out var s) && s.TryGetInt32(out var code) ? code : 0;
                    results[i] = (status, r.TryGetProperty("body", out var b) ? b.Clone() : default);
                    if (status != 429 && status < 500) continue;
                    again.Add(i);
                    if (r.TryGetProperty("headers", out var h) && int.TryParse(Str(h, "Retry-After"), out var seconds)) wait = Longer(wait, TimeSpan.FromSeconds(seconds));
                }
            }
            open = again;
            if (open.Count > 0 && round < Tries - 1) await Task.Delay(Shorter(Longer(wait, TimeSpan.FromSeconds(2 << round)), LongestWait), time, ct);
        }
        return results;
    }

    /// <summary>Nutzungsbericht als Tabelle, je Zeile Spalte und Wert.</summary>
    public async Task<List<Dictionary<string, string>>> ReportAsync(M365TenantEntity t, string name, CancellationToken ct)
    {
        var token = await TokenAsync(t, false, ct);
        var text = await TextAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/v1.0/reports/{name}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }, ct);
        return Csv(text);
    }

    /// <summary>Ändert etwas in Microsoft Graph. Nach einem Abbruch wiederholt es nichts, sonst entstünde ein Konto womöglich doppelt.</summary>
    public async Task<JsonElement> ChangeAsync(M365TenantEntity t, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        Guard(t);
        var token = await TokenAsync(t, false, ct);
        return (await SendAsync(() =>
        {
            var request = new HttpRequestMessage(method, GraphBase + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            return request;
        }, ct, once: true)).Answer;
    }

    /// <summary>So verweist Microsoft Graph auf ein Objekt, z. B. auf ein neues Mitglied einer Gruppe.</summary>
    public string Link(string id) => $"{GraphBase}/v1.0/directoryObjects/{id}";

    private static void Guard(M365TenantEntity t) { if (!t.Manage) throw new M365Exception(ManageOff); }
    public const string ManageOff = "Verwalten ist für dieses Microsoft 365 ausgeschaltet.";

    /// <summary>Lesebefehl von Exchange Online.</summary>
    /// <param name="select">Nur diese Angaben, das spart bei vielen Postfächern Zeit.</param>
    public Task<List<JsonElement>> ExchangeAsync(M365TenantEntity t, string command, IReadOnlyDictionary<string, object?> parameters, CancellationToken ct, string select = "")
        => command.StartsWith("Get-", StringComparison.Ordinal) ? InvokeAsync(t, command, parameters, select, false, ct) : throw new ArgumentException(command);

    /// <summary>Nur diese Befehle ändern etwas in Exchange.</summary>
    private static readonly HashSet<string> Writes = ["Set-Mailbox", "Add-MailboxPermission", "Remove-MailboxPermission", "Add-RecipientPermission", "Remove-RecipientPermission", "Add-DistributionGroupMember", "Remove-DistributionGroupMember"];
    public Task ExchangeChangeAsync(M365TenantEntity t, string command, IReadOnlyDictionary<string, object?> parameters, CancellationToken ct)
    {
        Guard(t);
        return Writes.Contains(command) ? InvokeAsync(t, command, parameters, "", true, ct) : throw new ArgumentException(command);
    }

    /// <summary>
    /// Derselbe Zugang, den Microsofts eigenes PowerShell-Modul für Exchange Online benutzt. Die dokumentierte Schnittstelle (v2.0) kennt weder Weiterleitungen am Postfach
    /// noch das Umwandeln oder Zugriffsrechte und verlangt ein anderes Recht.
    /// </summary>
    private async Task<List<JsonElement>> InvokeAsync(M365TenantEntity t, string command, IReadOnlyDictionary<string, object?> parameters, string select, bool once, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { CmdletInput = new { CmdletName = command, Parameters = parameters } });
        var next = $"{ExchangeBase}/adminapi/beta/{Uri.EscapeDataString(t.Directory)}/InvokeCommand{(select.Length > 0 ? "?$select=" + select : "")}";
        List<JsonElement> all = [];
        for (var page = 0; next.Length > 0 && page < 200; page++)
        {
            var (token, address) = (await TokenAsync(t, true, ct), next);
            var (_, answer, _) = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.TryAddWithoutValidation("X-AnchorMailbox", $"APP:SystemMailbox{{bb558c35-97f1-4cb9-8ff7-d53741dc928c}}@{t.Directory}");
                request.Headers.TryAddWithoutValidation("X-ResponseFormat", "json");
                request.Headers.TryAddWithoutValidation("X-CmdletName", command);
                request.Headers.TryAddWithoutValidation("Prefer", "odata.maxpagesize=1000");
                return request;
            }, ct, once: once);
            all.AddRange(Items(answer));
            next = Next(answer, ExchangeBase);
        }
        return all;
    }

    // ---- Darunter ----

    private static readonly JsonSerializerOptions Lean = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static TimeSpan Longer(TimeSpan a, TimeSpan b) => a > b ? a : b;
    private static TimeSpan Shorter(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>Die nächste Seite liegt immer beim selben Server. Woandershin geht das Token nicht.</summary>
    private static string Next(JsonElement answer, string home)
        => Str(answer, "@odata.nextLink") is { Length: > 0 } next && Uri.TryCreate(next, UriKind.Absolute, out var to) && Uri.TryCreate(home, UriKind.Absolute, out var at) && to.Scheme == at.Scheme && to.Authority == at.Authority ? next : "";

    /// <summary>Schickt eine Abfrage und wartet, wenn Microsoft darum bittet.</summary>
    /// <param name="once">Nur wiederholen, wenn Microsoft sie gar nicht erst angenommen hat.</param>
    private async Task<HttpResponseMessage> AskAsync(Func<HttpRequestMessage> make, CancellationToken ct, bool once = false)
    {
        for (var round = 0; ; round++)
        {
            HttpResponseMessage response;
            try
            {
                using var request = make();
                response = await http.CreateClient(MicrosoftSetup.HttpClientName).SendAsync(request, ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (once) throw new M365Exception("Microsoft hat nicht geantwortet. Vielleicht ist es trotzdem passiert, sieh nach, bevor du es noch einmal versuchst.");
                if (round >= Tries - 1) throw new M365Exception(MicrosoftSetup.NoAnswer);
                await Task.Delay(TimeSpan.FromSeconds(2 << round), time, ct);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.TooManyRequests && (once || (int)response.StatusCode < 500) || round >= Tries - 1) return response;
            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 << round);
            response.Dispose();
            await Task.Delay(Shorter(wait, LongestWait), time, ct);
        }
    }

    private async Task<(HttpStatusCode Status, JsonElement Answer, HttpResponseHeaders? Headers)> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct, bool fail = true, bool once = false)
    {
        using var response = await AskAsync(make, ct, once);
        var answer = Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if (fail && !response.IsSuccessStatusCode) throw Refused(response.StatusCode, answer);
        return (response.StatusCode, answer, response.Headers);
    }

    private async Task<string> TextAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        using var response = await AskAsync(make, ct);
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync(ct);
        // Berichte liegen hinter einer Umleitung mit eigenem, kurz gültigem Zugang. Das Token geht dorthin nicht mit.
        if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { IsAbsoluteUri: true, Scheme: "https" or "http" } to && (to.Scheme == "https" || GraphBase.StartsWith("http:", StringComparison.Ordinal)))
        {
            using var file = await AskAsync(() => new(HttpMethod.Get, to), ct);
            if (file.IsSuccessStatusCode) return await file.Content.ReadAsStringAsync(ct);
            throw new M365Exception(MicrosoftSetup.NoAnswer, file.StatusCode);
        }
        throw Refused(response.StatusCode, Parse(await response.Content.ReadAsByteArrayAsync(ct)));
    }

    private static JsonElement Parse(byte[] bytes)
    {
        if (bytes.Length == 0) return default;
        try { using var doc = JsonDocument.Parse(bytes); return doc.RootElement.Clone(); }
        catch (JsonException) { return default; }
    }

    internal static M365Exception Refused(HttpStatusCode status, JsonElement answer)
    {
        var error = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var e) ? e : default;
        var (code, detail) = (Str(error, "code"), Str(error, "message"));
        var text = status switch
        {
            HttpStatusCode.Unauthorized => "Microsoft nimmt die Anmeldung der Anwendung nicht an. Direkt nach dem Verbinden hilft es, ein paar Minuten zu warten.",
            HttpStatusCode.Forbidden => "Der Anwendung fehlt bei Microsoft das Recht dafür. Direkt nach dem Verbinden hilft es, ein paar Minuten zu warten, sonst verbinde neu.",
            HttpStatusCode.TooManyRequests => "Microsoft bremst gerade zu viele Abfragen. Bastion versucht es später wieder.",
            >= HttpStatusCode.InternalServerError => MicrosoftSetup.NoAnswer,
            _ => $"Microsoft hat die Abfrage nicht angenommen ({(int)status}).",
        };
        return new(text, status, code, detail);
    }

    internal static IEnumerable<JsonElement> Items(JsonElement e, string name = "value") => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
    /// <summary>Text ohne Nullzeichen, PostgreSQL lehnt sonst den ganzen Datensatz ab.</summary>
    internal static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Replace("\0", "", StringComparison.Ordinal) : "";

    /// <summary>Bericht im CSV-Format, mit Anführungszeichen und Zeilenumbrüchen in Werten.</summary>
    internal static List<Dictionary<string, string>> Csv(string text)
    {
        List<List<string>> lines = [];
        List<string> line = [];
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = text.StartsWith('\uFEFF') ? 1 : 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted) { if (c != '"') { if (c != '\0') cell.Append(c); } else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; continue; }
            switch (c)
            {
                case '"': quoted = true; break;
                case ',': line.Add(cell.ToString()); cell.Clear(); break;
                case '\n': line.Add(cell.ToString()); cell.Clear(); lines.Add(line); line = []; break;
                case '\r' or '\0': break;
                default: cell.Append(c); break;
            }
        }
        if (cell.Length > 0 || line.Count > 0) { line.Add(cell.ToString()); lines.Add(line); }
        if (lines.Count == 0) return [];
        var head = lines[0];
        return [.. lines.Skip(1).Where(l => l.Count > 1).Select(l => { Dictionary<string, string> row = new(StringComparer.OrdinalIgnoreCase); for (var i = 0; i < Math.Min(head.Count, l.Count); i++) row[head[i].Trim()] = l[i]; return row; })];
    }
}
