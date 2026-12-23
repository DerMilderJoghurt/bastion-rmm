using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Zeigt, für welche laufenden Container es ein neueres Image gibt (ab 0.67.0). Verglichen wird nur die Prüfsumme des Tags an der
/// Registry (HEAD, zählt bei Docker Hub nicht als Pull), geladen wird nichts. Der Agent meldet sich nur anonym an, hinterlegte
/// Zugangsdaten liest er nicht.
/// </summary>
internal static partial class DockerImages
{
    /// <param name="Registry">Host der Registry, z. B. registry-1.docker.io.</param>
    internal sealed record Reference(string Registry, string Repository, string Tag)
    {
        public string Shown => (Registry == Hub ? (Repository.StartsWith("library/", StringComparison.Ordinal) ? Repository[8..] : Repository) : $"{Registry}/{Repository}") + ":" + Tag;
    }

    private const string Hub = "registry-1.docker.io";
    private const int MaxImages = 100;
    private static readonly TimeSpan Keep = TimeSpan.FromHours(6);

    [GeneratedRegex(@"^[a-z0-9]+(?:[._-]+[a-z0-9]+)*(?:/[a-z0-9]+(?:[._-]+[a-z0-9]+)*)*$")] private static partial Regex Repository();
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$")] private static partial Regex Tag();

    /// <summary>
    /// Zerlegt einen Image-Namen wie Docker selbst; null bei fester Prüfsumme (name@sha256:…, soll sich nicht ändern) oder unlesbarem Namen.
    /// </summary>
    internal static Reference? Parse(string image)
    {
        if (image.Contains('@') || image.StartsWith("sha256:", StringComparison.Ordinal)) return null;
        var slash = image.IndexOf('/');
        var first = slash > 0 ? image[..slash] : "";
        var hasHost = first.Contains('.') || first.Contains(':') || first == "localhost";
        var registry = hasHost ? first : Hub;
        var rest = hasHost ? image[(slash + 1)..] : image;
        var colon = rest.LastIndexOf(':');
        var (name, tag) = colon > rest.LastIndexOf('/') ? (rest[..colon], rest[(colon + 1)..]) : (rest, "latest");
        if (registry is "docker.io" or "index.docker.io") registry = Hub;
        if (registry == Hub && !name.Contains('/')) name = "library/" + name;
        return Repository().IsMatch(name) && Tag().IsMatch(tag) && Uri.CheckHostName(registry.Split(':')[0]) != UriHostNameType.Unknown ? new Reference(registry, name, tag) : null;
    }

    /// <summary>„Bearer realm="https://…",service="…",scope="…"“ aus der Antwort der Registry; null, wenn die Adresse nicht https ist.</summary>
    internal static Uri? TokenAddress(AuthenticationHeaderValue? challenge, string repository)
    {
        if (challenge?.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) != true) return null;
        string? Get(string key) => Regex.Match(challenge.Parameter ?? "", $"(?:^|[,\\s]){key}=\"([^\"]*)\"") is { Success: true } m ? m.Groups[1].Value : null;
        if (!Uri.TryCreate(Get("realm"), UriKind.Absolute, out var realm) || realm.Scheme != "https") return null;
        var query = "scope=" + Uri.EscapeDataString($"repository:{repository}:pull") + (Get("service") is { } service ? "&service=" + Uri.EscapeDataString(service) : "");
        return new UriBuilder(realm) { Query = query }.Uri;
    }

    private enum Outcome { Found, Private, Missing, Failed }
    private static readonly ConcurrentDictionary<Reference, (Outcome Outcome, string? Digest, DateTime At)> Cache = new();

    private static readonly string[] Manifests = ["application/vnd.oci.image.index.v1+json", "application/vnd.docker.distribution.manifest.list.v2+json",
        "application/vnd.oci.image.manifest.v1+json", "application/vnd.docker.distribution.manifest.v2+json"];

    private static async Task<(Outcome, string?)> DigestAsync(HttpClient http, Reference image)
    {
        if (Cache.TryGetValue(image, out var known) && DateTime.UtcNow - known.At < Keep) return (known.Outcome, known.Digest);
        var (outcome, digest) = await AskAsync(http, image);
        // Fehler nur kurz merken, sonst bliebe eine kurze Störung den halben Tag stehen.
        Cache[image] = (outcome, digest, outcome == Outcome.Failed ? DateTime.UtcNow - Keep + TimeSpan.FromMinutes(15) : DateTime.UtcNow);
        return (outcome, digest);
    }

    private static async Task<(Outcome, string?)> AskAsync(HttpClient http, Reference image)
    {
        try
        {
            async Task<HttpResponseMessage> Head(string? token)
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, $"https://{image.Registry}/v2/{image.Repository}/manifests/{image.Tag}");
                foreach (var type in Manifests) request.Headers.Accept.ParseAdd(type);
                if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return await http.SendAsync(request);
            }
            var response = await Head(null);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var address = TokenAddress(response.Headers.WwwAuthenticate.FirstOrDefault(), image.Repository);
                response.Dispose();
                if (address is null) return (Outcome.Private, null);
                using var answer = await http.GetAsync(address);
                if (answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (Outcome.Private, null);
                answer.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
                var token = json.RootElement.TryGetProperty("token", out var t) ? t.GetString() : json.RootElement.TryGetProperty("access_token", out t) ? t.GetString() : null;
                response = await Head(token);
            }
            using (response)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (Outcome.Private, null);
                if (response.StatusCode == HttpStatusCode.NotFound) return (Outcome.Missing, null);
                if (!response.IsSuccessStatusCode || !response.Headers.TryGetValues("Docker-Content-Digest", out var digest)) return (Outcome.Failed, null);
                return (Outcome.Found, digest.First());
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { return (Outcome.Failed, null); }
    }

    private sealed record Row(string Id, string[]? Names);
    private sealed record Config(string? Image);
    private sealed record Inspect(string? Image, Config? Config);
    private sealed record ImageInfo(string[]? RepoDigests);

    public static async Task<List<ExtraUpdateDto>> ScanAsync(List<string> notes)
    {
        if (DockerActions.Socket() is not { } socket) return [];
        using var docker = DockerActions.Client(socket, TimeSpan.FromSeconds(30));
        var containers = new List<(string Name, Reference Image, string[] Digests)>();
        try
        {
            // Nur laufende: Ein gestoppter Container holt sich ohnehin erst beim Start wieder etwas.
            foreach (var c in (await docker.GetFromJsonAsync<List<Row>>("containers/json", JsonSerializerOptions.Web) ?? []).Take(300))
            {
                // Der Name aus der Einrichtung zählt: In der Liste steht nur noch die Prüfsumme, sobald der Tag lokal weitergewandert ist.
                var inspect = await docker.GetFromJsonAsync<Inspect>($"containers/{c.Id}/json", JsonSerializerOptions.Web);
                if (inspect?.Config?.Image is not { } name || inspect.Image is not { } imageId || Parse(name) is not { } image) continue;
                using var answer = await docker.GetAsync($"images/{imageId}/json");
                if (!answer.IsSuccessStatusCode) continue;
                var digests = ((await answer.Content.ReadFromJsonAsync<ImageInfo>(JsonSerializerOptions.Web))?.RepoDigests ?? []).Select(d => d[(d.IndexOf('@') + 1)..]).ToArray();
                // Ohne Prüfsumme einer Registry ist das Image hier gebaut worden, da gibt es nichts zu vergleichen.
                if (digests.Length > 0) containers.Add(((c.Names?.FirstOrDefault() ?? c.Id[..12]).TrimStart('/'), image, digests));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or OperationCanceledException or JsonException) { notes.Add("Docker antwortet nicht: " + ex.Message); return []; }

        using var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Agent");
        var images = containers.Select(c => c.Image).Distinct().Take(MaxImages).ToList();
        var results = new ConcurrentDictionary<Reference, (Outcome Outcome, string? Digest)>();
        await Parallel.ForEachAsync(images, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (image, _) => results[image] = await DigestAsync(http, image));

        void Note(Outcome outcome, string text)
        {
            var names = results.Where(r => r.Value.Outcome == outcome).Select(r => r.Key.Shown).Order(StringComparer.Ordinal).ToList();
            if (names.Count > 0) notes.Add($"{text}: {string.Join(", ", names.Take(8))}{(names.Count > 8 ? $" und {names.Count - 8} weitere" : "")}");
        }
        Note(Outcome.Private, "Docker-Images aus einer Registry mit Anmeldung, nicht prüfbar");
        Note(Outcome.Missing, "Docker-Images, deren Tag es an der Registry nicht mehr gibt");
        Note(Outcome.Failed, "Docker-Images, deren Registry nicht geantwortet hat");
        return containers.Where(c => results.TryGetValue(c.Image, out var r) && r.Digest is { } digest && !c.Digests.Contains(digest))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new ExtraUpdateDto("docker:" + c.Name, c.Name, "docker", Short(c.Digests[0]), Short(results[c.Image].Digest!), null, $"Für {c.Image.Shown} gibt es ein neueres Image.")).ToList();
    }

    private static string Short(string digest) => digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length > 19 ? digest[7..19] : digest;
}
