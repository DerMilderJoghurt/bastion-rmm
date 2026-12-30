using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using DnsClient;
using DnsClient.Protocol;

namespace Bastion.Server.Tls;

/// <summary>Let's Encrypt hat kein Zertifikat ausgestellt. Der Text ist für den Benutzer.</summary>
public sealed class AcmeException(string message) : Exception(message);

/// <summary>Holt ein Zertifikat bei Let's Encrypt (ACME). Der Nachweis, dass einem die Domain gehört, geht über Port 80 oder über einen DNS-Eintrag.</summary>
public sealed class AcmeOrder(IHttpClientFactory clients, ILogger<AcmeOrder> logger)
{
    public const string HttpClientName = "acme", DnsClientName = "dns-provider", ChallengePath = "/.well-known/acme-challenge";
    public const string Http = "http", Dns = "dns";

    private readonly ConcurrentDictionary<string, string> _answers = new();

    /// <summary>Hier holt sich Let's Encrypt die Antwort ab, immer über Port 80 und ohne Anmeldung.</summary>
    public static IResult Endpoint(string token, AcmeOrder order) => order._answers.TryGetValue(token, out var answer) ? Results.Text(answer, "application/octet-stream") : Results.NotFound();

    /// <param name="Directory">Adresse der Zertifizierungsstelle.</param>
    /// <param name="Account">Schlüssel des Kontos als PEM, null = neues Konto.</param>
    /// <param name="Fields">Zugangsdaten für den DNS-Anbieter.</param>
    public sealed record Request(Uri Directory, string? Account, IReadOnlyList<string> Names, string Way, DnsProvider? Provider, IReadOnlyDictionary<string, string> Fields);

    /// <param name="Pfx">Zertifikat mit Schlüssel und Zwischenzertifikaten, ohne Kennwort.</param>
    public sealed record Result(byte[] Pfx, string Account);

    public async Task<Result> RunAsync(Request r, Action<string> step, CancellationToken ct)
    {
        try
        {
            step("Bei Let's Encrypt anmelden");
            var account = r.Account is null ? KeyFactory.NewKey(KeyAlgorithm.ES256) : KeyFactory.FromPem(r.Account);
            var acme = new AcmeContext(r.Directory, account, new AcmeHttpClient(r.Directory, clients.CreateClient(HttpClientName)));
            await acme.NewAccount([], termsOfServiceAgreed: true).WaitAsync(ct);
            step("Zertifikat bestellen");
            var order = await acme.NewOrder([.. r.Names]).WaitAsync(ct);
            List<Proof> open = [];
            foreach (var a in await order.Authorizations().WaitAsync(ct))
            {
                var state = await a.Resource().WaitAsync(ct);
                if (state.Status == AuthorizationStatus.Valid) continue;
                var name = state.Identifier.Value;
                var challenge = await (r.Way == Http ? a.Http() : a.Dns()).WaitAsync(ct) ?? throw new AcmeException($"Let's Encrypt bietet für „{name}“ diesen Weg nicht an.");
                open.Add(new(a, challenge, name, account.DnsTxt(challenge.Token)));
            }
            if (r.Way == Http) await ByWebAsync(open, step, ct);
            else if (r.Provider is { Single: true }) foreach (var p in open) await ByDnsAsync(r, [p], step, ct);
            else if (open.Count > 0) await ByDnsAsync(r, open, step, ct);

            step("Zertifikat abholen");
            var key = KeyFactory.NewKey(KeyAlgorithm.ES256);
            var chain = await order.Generate(new CsrInfo { CommonName = r.Names[0].Length <= 64 ? r.Names[0] : null }, key, null, 30).WaitAsync(ct);
            var read = CertificateReader.Read(Encoding.UTF8.GetBytes(chain.ToPem(key)), null, null);
            return read.Pfx is { } pfx ? new(pfx, account.ToPem()) : throw new AcmeException(read.Error!);
        }
        catch (AcmeRequestException ex)
        {
            logger.LogWarning("Let's Encrypt lehnt ab: {Type} {Detail}", ex.Error?.Type, ex.Error?.Detail);
            throw new AcmeException(Explain(ex.Error?.Type, ex.Error?.Detail));
        }
        catch (Certes.AcmeException ex) { throw new AcmeException($"Let's Encrypt hat kein Zertifikat ausgestellt: {ex.Message}"); }
        catch (HttpRequestException) { throw new AcmeException("Let's Encrypt ist von diesem Server aus nicht erreichbar."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AcmeException("Let's Encrypt antwortet nicht."); }
    }

    private sealed record Proof(IAuthorizationContext Authorization, IChallengeContext Challenge, string Name, string Txt);

    private async Task ByWebAsync(List<Proof> open, Action<string> step, CancellationToken ct)
    {
        try
        {
            foreach (var p in open) _answers[p.Challenge.Token] = p.Challenge.KeyAuthz;
            step("Let's Encrypt ruft diesen Server über Port 80 auf");
            foreach (var p in open) await ProveAsync(p, ct);
        }
        finally { foreach (var p in open) _answers.TryRemove(p.Challenge.Token, out _); }
    }

    private async Task ByDnsAsync(Request r, List<Proof> open, Action<string> step, CancellationToken ct)
    {
        var provider = r.Provider ?? throw new AcmeException("Wähle zuerst einen DNS-Anbieter.");
        DnsCall Call(CancellationToken t) => new(clients.CreateClient(DnsClientName), provider.Name, r.Fields, t);
        var dns = new LookupClient(new LookupClientOptions { UseCache = false, Timeout = TimeSpan.FromSeconds(4), Retries = 1, ThrowDnsErrors = false });
        List<(string Name, string Value)> set = [];
        try
        {
            step($"DNS-Eintrag bei {provider.Name} setzen");
            foreach (var p in open)
            {
                var name = await TargetAsync(dns, $"_acme-challenge.{p.Name}", ct);
                set.Add((name, p.Txt));
                await provider.AddAsync(Call(ct), name, p.Txt);
            }
            step("Warten, bis alle Nameserver den Eintrag kennen");
            await VisibleAsync(dns, set, provider.Patience, ct);
            step("Let's Encrypt prüft den DNS-Eintrag");
            foreach (var p in open) await ProveAsync(p, ct);
        }
        catch (DnsProviderException ex) { throw new AcmeException(ex.Message); }
        finally
        {
            foreach (var (name, value) in set)
                try { using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1)); await provider.RemoveAsync(Call(limit.Token), name, value); }
                catch (Exception ex) when (ex is DnsProviderException or OperationCanceledException or InvalidOperationException) { logger.LogWarning("DNS-Eintrag {Name} bei {Provider} nicht gelöscht: {Message}", name, provider.Name, ex.Message); }
        }
    }

    private static async Task ProveAsync(Proof p, CancellationToken ct)
    {
        await p.Challenge.Validate().WaitAsync(ct);
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(i < 5 ? 1 : 3), ct);
            var state = await p.Authorization.Resource().WaitAsync(ct);
            if (state.Status == AuthorizationStatus.Valid) return;
            if (state.Status is not AuthorizationStatus.Pending)
            {
                var error = (await p.Challenge.Resource().WaitAsync(ct)).Error;
                throw new AcmeException($"{p.Name}: {Explain(error?.Type, error?.Detail)}");
            }
        }
        throw new AcmeException($"{p.Name}: Let's Encrypt hat den Nachweis nicht rechtzeitig geprüft.");
    }

    /// <summary>Zeigt der Name mit einem CNAME woanders hin, gehört der Eintrag dorthin.</summary>
    private static async Task<string> TargetAsync(LookupClient dns, string name, CancellationToken ct)
    {
        for (var i = 0; i < 8; i++)
        {
            try
            {
                if ((await dns.QueryAsync(name, QueryType.CNAME, cancellationToken: ct)).Answers.CnameRecords().FirstOrDefault() is not { } next) return name;
                name = next.CanonicalName.Value.TrimEnd('.').ToLowerInvariant();
            }
            catch (DnsResponseException) { return name; }
        }
        return name;
    }

    /// <summary>Fragt die zuständigen Nameserver direkt, bis alle den Eintrag kennen. Fragt Let's Encrypt zu früh, zählt das als Fehlversuch.</summary>
    private static async Task VisibleAsync(LookupClient dns, List<(string Name, string Value)> set, TimeSpan patience, CancellationToken ct)
    {
        var end = DateTime.UtcNow + patience;
        var servers = new Dictionary<string, List<NameServer>>();
        foreach (var name in set.Select(s => s.Name).Distinct()) servers[name] = await ServersAsync(dns, name, ct);
        // Lassen sich die Nameserver von hier nicht fragen (Port 53 gesperrt), bleibt nur Warten.
        if (servers.Values.All(s => s.Count == 0)) { await Task.Delay(TimeSpan.FromSeconds(90), ct); return; }
        for (var missing = ""; ; await Task.Delay(TimeSpan.FromSeconds(4), ct))
        {
            missing = "";
            foreach (var (name, value) in set)
                foreach (var server in servers[name])
                    try
                    {
                        var answer = await dns.QueryServerAsync([server], name, QueryType.TXT, cancellationToken: ct);
                        if (!answer.Answers.TxtRecords().Any(t => string.Concat(t.Text) == value)) { missing = name; break; }
                    }
                    catch (DnsResponseException) { }
            if (missing.Length == 0) return;
            if (DateTime.UtcNow > end) throw new AcmeException($"Der Eintrag „{missing}“ ist nach {patience.TotalMinutes:0} Minuten noch nicht bei allen Nameservern angekommen. Bastion versucht es später noch einmal.");
        }
    }

    private static async Task<List<NameServer>> ServersAsync(LookupClient dns, string name, CancellationToken ct)
    {
        try
        {
            for (var zone = name; zone.Contains('.'); zone = zone[(zone.IndexOf('.') + 1)..])
            {
                if ((await dns.QueryAsync(zone, QueryType.NS, cancellationToken: ct)).Answers.NsRecords().ToList() is not { Count: > 0 } found) continue;
                List<NameServer> list = [];
                foreach (var ns in found)
                    if ((await dns.QueryAsync(ns.NSDName, QueryType.A, cancellationToken: ct)).Answers.ARecords().FirstOrDefault() is { } a) list.Add(new(a.Address));
                return list;
            }
        }
        catch (DnsResponseException) { }
        return [];
    }

    private static string Explain(string? type, string? detail)
    {
        var why = (type?[(type.LastIndexOf(':') + 1)..]) switch
        {
            "connection" => "Let's Encrypt erreicht diesen Server nicht über Port 80. Leite Port 80 aus dem Internet auf Bastion weiter, oder nimm den Weg über DNS.",
            "dns" => "Zu diesem Namen gibt es im öffentlichen DNS nichts Passendes.",
            "unauthorized" or "incorrectResponse" => "Unter diesem Namen antwortet ein anderer Server, oder der DNS-Eintrag stimmt nicht.",
            "caa" => "Ein CAA-Eintrag im DNS verbietet Let's Encrypt für diese Domain.",
            "rateLimited" => "Let's Encrypt lässt gerade keine weiteren Versuche zu. Warte und versuche es später noch einmal.",
            "rejectedIdentifier" => "Für diesen Namen stellt Let's Encrypt kein Zertifikat aus.",
            _ => "Let's Encrypt hat abgelehnt.",
        };
        return string.IsNullOrWhiteSpace(detail) ? why : $"{why} Meldung: {(detail.Length > 300 ? detail[..300] : detail)}";
    }
}
