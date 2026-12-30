using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bastion.Server.Tls;

/// <summary>Bei diesem DNS-Anbieter ging etwas schief. Der Text ist für den Benutzer.</summary>
public sealed class DnsProviderException(string message) : Exception(message);

/// <summary>DNS-Anbieter, bei denen Bastion den Eintrag für Let's Encrypt selbst setzt und wieder löscht.</summary>
public abstract class DnsProvider
{
    /// <param name="Secret">Wird verschlüsselt gespeichert und nie wieder gezeigt.</param>
    public sealed record Field(string Key, string Label, string Hint = "", bool Secret = true, bool Needed = true);

    public abstract string Key { get; }
    public abstract string Name { get; }
    public abstract string Help { get; }
    public abstract IReadOnlyList<Field> Fields { get; }
    /// <summary>Der Anbieter hält nur einen TXT-Eintrag je Name. Dann geht ein Name nach dem anderen.</summary>
    public virtual bool Single => false;
    /// <summary>So lange braucht ein neuer Eintrag höchstens, bis ihn alle Nameserver kennen.</summary>
    public virtual TimeSpan Patience => TimeSpan.FromMinutes(5);

    /// <param name="name">Voller Name ohne Punkt am Ende, z. B. _acme-challenge.rmm.example.de</param>
    public abstract Task AddAsync(DnsCall call, string name, string value);
    public abstract Task RemoveAsync(DnsCall call, string name, string value);

    public static readonly IReadOnlyList<DnsProvider> All = [new Cloudflare(), new Hetzner(), new Ionos(), new Netcup(), new DeSec(), new DigitalOcean(), new DuckDns(), new OwnHook()];
    public static DnsProvider? Find(string? key) => All.FirstOrDefault(p => p.Key == key);

    /// <summary>rmm.example.de, example.de, de: Welche davon die Zone ist, weiß nur der Anbieter.</summary>
    protected static IEnumerable<string> Suffixes(string name)
    {
        for (var rest = name; rest.Contains('.'); rest = rest[(rest.IndexOf('.') + 1)..]) yield return rest;
    }

    protected static string Relative(string name, string zone) => name == zone ? "@" : name[..^(zone.Length + 1)];
    protected static string Quoted(string value) => $"\"{value}\"";
    protected static bool Is(JsonNode? content, string value) => ((string?)content)?.Trim('"') == value;
    protected static DnsProviderException NoZone(string name) => new($"Die Domain zu „{name}“ gibt es in diesem Konto nicht, oder der Zugang darf sie nicht ändern.");

    private sealed class Cloudflare : DnsProvider
    {
        public override string Key => "cloudflare";
        public override string Name => "Cloudflare";
        public override string Help => "Lege unter „Mein Profil“ → „API-Token“ einen Token mit der Vorlage „Zone-DNS bearbeiten“ an, nur für diese Domain.";
        public override IReadOnlyList<Field> Fields { get; } = [new("token", "API-Token")];
        private const string Base = "https://api.cloudflare.com/client/v4";
        private static void Sign(DnsCall c) => c.Auth = new("Bearer", c["token"]);

        private static async Task<string> ZoneAsync(DnsCall c, string name)
        {
            Sign(c);
            foreach (var zone in Suffixes(name))
                if ((await c.GetAsync($"{Base}/zones?name={Uri.EscapeDataString(zone)}"))?["result"] is JsonArray { Count: > 0 } list) return (string)list[0]!["id"]!;
            throw NoZone(name);
        }

        public override async Task AddAsync(DnsCall call, string name, string value)
            => await call.SendAsync(HttpMethod.Post, $"{Base}/zones/{await ZoneAsync(call, name)}/dns_records", new { type = "TXT", name, content = Quoted(value), ttl = 120 });

        public override async Task RemoveAsync(DnsCall call, string name, string value)
        {
            var zone = await ZoneAsync(call, name);
            foreach (var r in (await call.GetAsync($"{Base}/zones/{zone}/dns_records?type=TXT&name={Uri.EscapeDataString(name)}"))?["result"] as JsonArray ?? [])
                if (Is(r?["content"], value)) await call.SendAsync(HttpMethod.Delete, $"{Base}/zones/{zone}/dns_records/{r!["id"]}");
        }
    }

    private sealed class Hetzner : DnsProvider
    {
        public override string Key => "hetzner";
        public override string Name => "Hetzner";
        public override string Help => "Lege in der Hetzner Console im Projekt mit der Domain unter „Sicherheit“ → „API-Tokens“ einen Token mit „Lesen und Schreiben“ an.";
        public override IReadOnlyList<Field> Fields { get; } = [new("token", "API-Token")];
        private const string Base = "https://api.hetzner.cloud/v1";

        private static async Task<string> ZoneAsync(DnsCall c, string name)
        {
            c.Auth = new("Bearer", c["token"]);
            foreach (var zone in Suffixes(name))
                if ((await c.GetAsync($"{Base}/zones?name={Uri.EscapeDataString(zone)}"))?["zones"] is JsonArray { Count: > 0 }) return zone;
            throw NoZone(name);
        }

        private static async Task ChangeAsync(DnsCall c, string name, string value, string what, object body)
        {
            var zone = await ZoneAsync(c, name);
            await c.SendAsync(HttpMethod.Post, $"{Base}/zones/{zone}/rrsets/{Uri.EscapeDataString(Relative(name, zone))}/TXT/actions/{what}", body);
        }

        public override Task AddAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, "add_records", new { ttl = 120, records = new[] { new { value = Quoted(value) } } });
        public override Task RemoveAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, "remove_records", new { records = new[] { new { value = Quoted(value) } } });
    }

    private sealed class Ionos : DnsProvider
    {
        public override string Key => "ionos";
        public override string Name => "IONOS";
        public override string Help => "Lege unter developer.hosting.ionos.de einen API-Schlüssel an. Er besteht aus zwei Teilen: öffentliches Präfix und Geheimnis.";
        public override IReadOnlyList<Field> Fields { get; } = [new("prefix", "Öffentliches Präfix", Secret: false), new("secret", "Geheimnis")];
        private const string Base = "https://api.hosting.ionos.com/dns/v1/zones";

        private static async Task<(string Id, List<JsonNode> Records)> ReadAsync(DnsCall c, string name)
        {
            c.Headers["X-API-Key"] = $"{c["prefix"]}.{c["secret"]}";
            var zones = await c.GetAsync(Base) as JsonArray ?? [];
            foreach (var zone in Suffixes(name))
                if (zones.FirstOrDefault(z => (string?)z?["name"] == zone)?["id"] is { } id)
                    return ((string)id!, [.. ((await c.GetAsync($"{Base}/{id}?recordName={Uri.EscapeDataString(name)}&recordType=TXT"))?["records"] as JsonArray ?? []).OfType<JsonNode>()]);
            throw NoZone(name);
        }

        public override async Task AddAsync(DnsCall call, string name, string value)
        {
            var (zone, records) = await ReadAsync(call, name);
            // Ersetzt alle TXT-Einträge dieses Namens, deshalb gehen die vorhandenen mit.
            await call.SendAsync(HttpMethod.Patch, $"{Base}/{zone}", new JsonArray([.. records.Select(r => r.DeepClone()), new JsonObject { ["name"] = name, ["content"] = value, ["ttl"] = 300, ["type"] = "TXT" }]));
        }

        public override async Task RemoveAsync(DnsCall call, string name, string value)
        {
            var (zone, records) = await ReadAsync(call, name);
            foreach (var r in records.Where(r => (string?)r["name"] == name && Is(r["content"], value))) await call.SendAsync(HttpMethod.Delete, $"{Base}/{zone}/records/{r["id"]}");
        }
    }

    private sealed class Netcup : DnsProvider
    {
        public override string Key => "netcup";
        public override string Name => "netcup";
        public override string Help => "API-Schlüssel und API-Kennwort legst du im Customer Control Panel unter „Stammdaten“ → „API“ an. Neue Einträge brauchen dort bis zu 15 Minuten.";
        public override IReadOnlyList<Field> Fields { get; } = [new("customer", "Kundennummer", Secret: false), new("key", "API-Schlüssel"), new("password", "API-Kennwort")];
        public override TimeSpan Patience => TimeSpan.FromMinutes(20);
        private const string Url = "https://ccp.netcup.net/run/webservice/servers/endpoint.php?JSON";

        private static async Task<JsonNode?> AskAsync(DnsCall c, string action, string? session, JsonObject more, bool quiet = false)
        {
            more["customernumber"] = c["customer"];
            more["apikey"] = c["key"];
            if (session is not null) more["apisessionid"] = session;
            var answer = await c.SendAsync(HttpMethod.Post, Url, new JsonObject { ["action"] = action, ["param"] = more });
            if ((string?)answer?["status"] == "success") return answer["responsedata"];
            return quiet ? null : throw new DnsProviderException($"netcup meldet: {(string?)answer?["longmessage"] ?? (string?)answer?["shortmessage"] ?? "unbekannter Fehler"}");
        }

        private static async Task ChangeAsync(DnsCall c, string name, string value, bool add)
        {
            var session = (string?)(await AskAsync(c, "login", null, new() { ["apipassword"] = c["password"] }))?["apisessionid"] ?? throw new DnsProviderException("netcup hat die Anmeldung nicht angenommen.");
            try
            {
                foreach (var zone in Suffixes(name))
                {
                    if (await AskAsync(c, "infoDnsRecords", session, new() { ["domainname"] = zone }, quiet: true) is not { } info) continue;
                    var record = add ? new JsonObject { ["hostname"] = Relative(name, zone), ["type"] = "TXT", ["destination"] = value }
                        : (info["dnsrecords"] as JsonArray ?? []).FirstOrDefault(r => (string?)r?["type"] == "TXT" && Is(r["destination"], value))?.DeepClone() as JsonObject;
                    if (record is null) return;
                    if (!add) record["deleterecord"] = true;
                    await AskAsync(c, "updateDnsRecords", session, new() { ["domainname"] = zone, ["dnsrecordset"] = new JsonObject { ["dnsrecords"] = new JsonArray(record) } });
                    return;
                }
                throw NoZone(name);
            }
            finally { try { await AskAsync(c, "logout", session, [], quiet: true); } catch (DnsProviderException) { } }
        }

        public override Task AddAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, true);
        public override Task RemoveAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, false);
    }

    private sealed class DeSec : DnsProvider
    {
        public override string Key => "desec";
        public override string Name => "deSEC";
        public override string Help => "Lege unter desec.io → „Token Management“ einen Token an.";
        public override IReadOnlyList<Field> Fields { get; } = [new("token", "Token")];
        private const string Base = "https://desec.io/api/v1/domains/";

        private static async Task ChangeAsync(DnsCall c, string name, string value, bool add)
        {
            c.Auth = new("Token", c["token"]);
            var zone = (string?)(await c.GetAsync($"{Base}?owns_qname={Uri.EscapeDataString(name)}") as JsonArray)?.FirstOrDefault()?["name"] ?? throw NoZone(name);
            var (sub, url) = (Relative(name, zone), $"{Base}{zone}/rrsets/");
            var now = await c.GetAsync($"{url}{sub}/TXT/", missing: true);
            List<string> records = [.. (now?["records"] as JsonArray ?? []).Select(r => (string)r!)];
            if (add) records.Add(Quoted(value)); else if (records.RemoveAll(r => r.Trim('"') == value) == 0) return;
            if (now is null) await c.SendAsync(HttpMethod.Post, url, new { subname = sub, type = "TXT", ttl = 3600, records });
            else await c.SendAsync(HttpMethod.Patch, $"{url}{sub}/TXT/", new { records });
        }

        public override Task AddAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, true);
        public override Task RemoveAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, false);
    }

    private sealed class DigitalOcean : DnsProvider
    {
        public override string Key => "digitalocean";
        public override string Name => "DigitalOcean";
        public override string Help => "Lege unter „API“ → „Tokens“ einen Token an, der Domains lesen, anlegen und löschen darf.";
        public override IReadOnlyList<Field> Fields { get; } = [new("token", "API-Token")];
        private const string Base = "https://api.digitalocean.com/v2/domains";

        private static async Task<string> ZoneAsync(DnsCall c, string name)
        {
            c.Auth = new("Bearer", c["token"]);
            foreach (var zone in Suffixes(name)) if (await c.GetAsync($"{Base}/{zone}", missing: true) is not null) return zone;
            throw NoZone(name);
        }

        public override async Task AddAsync(DnsCall call, string name, string value)
        {
            var zone = await ZoneAsync(call, name);
            await call.SendAsync(HttpMethod.Post, $"{Base}/{zone}/records", new { type = "TXT", name = Relative(name, zone), data = value, ttl = 30 });
        }

        public override async Task RemoveAsync(DnsCall call, string name, string value)
        {
            var zone = await ZoneAsync(call, name);
            foreach (var r in (await call.GetAsync($"{Base}/{zone}/records?type=TXT&name={Uri.EscapeDataString(name)}"))?["domain_records"] as JsonArray ?? [])
                if (Is(r?["data"], value)) await call.SendAsync(HttpMethod.Delete, $"{Base}/{zone}/records/{r!["id"]}");
        }
    }

    private sealed class DuckDns : DnsProvider
    {
        public override string Key => "duckdns";
        public override string Name => "DuckDNS";
        public override string Help => "Der Token steht auf der Seite von DuckDNS, sobald du dort angemeldet bist.";
        public override IReadOnlyList<Field> Fields { get; } = [new("token", "Token")];
        public override bool Single => true;

        private static async Task ChangeAsync(DnsCall c, string name, string value, bool clear)
        {
            var parts = name.Split('.');
            if (parts.Length < 3 || parts[^2] != "duckdns" || parts[^1] != "org") throw NoZone(name);
            var answer = await c.TextAsync($"https://www.duckdns.org/update?domains={Uri.EscapeDataString(parts[^3])}&token={Uri.EscapeDataString(c["token"])}&txt={Uri.EscapeDataString(value)}&clear={(clear ? "true" : "false")}");
            if (!answer.TrimStart().StartsWith("OK", StringComparison.Ordinal)) throw new DnsProviderException("DuckDNS hat den Eintrag nicht angenommen. Prüfe Token und Name.");
        }

        public override Task AddAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, false);
        public override Task RemoveAsync(DnsCall call, string name, string value) => ChangeAsync(call, name, value, true);
    }

    /// <summary>Dasselbe Format wie „httpreq“ bei lego und Traefik.</summary>
    private sealed class OwnHook : DnsProvider
    {
        public override string Key => "webhook";
        public override string Name => "Eigener Webhook";
        public override string Help => "Für jeden anderen Anbieter: Bastion ruft deine Adresse mit /present und /cleanup auf und schickt {\"fqdn\", \"value\"} als JSON. Setze oder lösche dort den TXT-Eintrag, z. B. mit n8n.";
        public override IReadOnlyList<Field> Fields { get; } = [new("url", "Adresse", "https://n8n.example.de/webhook/dns", Secret: false), new("user", "Benutzer", "Kann leer bleiben", Secret: false, Needed: false), new("password", "Kennwort", "Kann leer bleiben", Needed: false)];
        public override TimeSpan Patience => TimeSpan.FromMinutes(15);

        private static Task CallAsync(DnsCall c, string what, string name, string value)
        {
            if (c["user"].Length > 0) c.Auth = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c["user"]}:{c["password"]}")));
            return c.TextAsync($"{c["url"].TrimEnd('/')}/{what}", new { fqdn = name + ".", value });
        }

        public override Task AddAsync(DnsCall call, string name, string value) => CallAsync(call, "present", name, value);
        public override Task RemoveAsync(DnsCall call, string name, string value) => CallAsync(call, "cleanup", name, value);
    }
}

/// <summary>Ein Aufruf beim DNS-Anbieter samt Zugangsdaten. Adressen und Zugangsdaten kommen nie in eine Meldung.</summary>
public sealed class DnsCall(HttpClient http, string provider, IReadOnlyDictionary<string, string> fields, CancellationToken ct)
{
    public AuthenticationHeaderValue? Auth { get; set; }
    public Dictionary<string, string> Headers { get; } = [];
    public string this[string key] => fields.GetValueOrDefault(key) ?? "";

    public Task<JsonNode?> GetAsync(string url, bool missing = false) => SendAsync(HttpMethod.Get, url, null, missing);

    public async Task<JsonNode?> SendAsync(HttpMethod method, string url, object? body = null, bool missing = false)
    {
        var text = await RawAsync(method, url, body, missing);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { throw new DnsProviderException($"{provider} antwortet unverständlich."); }
    }

    public async Task<string> TextAsync(string url, object? body = null) => await RawAsync(body is null ? HttpMethod.Get : HttpMethod.Post, url, body, false) ?? "";

    private async Task<string?> RawAsync(HttpMethod method, string url, object? body, bool missing)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = Auth;
            foreach (var (k, v) in Headers) request.Headers.TryAddWithoutValidation(k, v);
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            try
            {
                using var answer = await http.SendAsync(request, ct);
                if (answer.StatusCode == HttpStatusCode.TooManyRequests && attempt < 3)
                {
                    await Task.Delay(answer.Headers.RetryAfter?.Delta is { } wait && wait < TimeSpan.FromMinutes(1) ? wait : TimeSpan.FromSeconds(10), ct);
                    continue;
                }
                if (missing && answer.StatusCode == HttpStatusCode.NotFound) return null;
                var text = await answer.Content.ReadAsStringAsync(ct);
                if (answer.IsSuccessStatusCode) return text;
                throw new DnsProviderException(answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? $"{provider} nimmt die Zugangsdaten nicht an, oder sie dürfen DNS-Einträge nicht ändern."
                    : $"{provider} meldet Fehler {(int)answer.StatusCode}{(Reason(text) is { Length: > 0 } why ? $": {why}" : ".")}");
            }
            catch (HttpRequestException) { throw new DnsProviderException($"{provider} ist nicht erreichbar."); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new DnsProviderException($"{provider} antwortet nicht."); }
        }
    }

    /// <summary>Die Fehlermeldung aus der Antwort, egal wie der Anbieter sie nennt.</summary>
    private static string? Reason(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            var first = node is JsonArray a ? a.FirstOrDefault() : (node?["errors"] as JsonArray)?.FirstOrDefault() ?? node?["error"] ?? node;
            var why = first is JsonValue v ? v.ToString() : (string?)(first?["message"] ?? first?["detail"]);
            return why is null ? null : why.Length > 200 ? why[..200] : why;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}
