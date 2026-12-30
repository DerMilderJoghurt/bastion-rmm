using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Tls;

/// <summary>
/// Welches Zertifikat Bastion zeigt (ab 0.113.0): das bisherige, ein hochgeladenes oder eines von Let's Encrypt. Ein neues ist erst vorgemerkt, damit vor dem Umstellen
/// zu sehen ist, welche Geräte es nicht annehmen würden. Agents ab <see cref="AgentFeatures.CertificateMinVersion"/> lassen es sich vom Server nachweisen.
/// </summary>
public sealed class ServerCertificates(CertificateProvider provider, IDataProtectionProvider protection, IOptions<BastionOptions> options, AcmeOrder orders, IServiceScopeFactory scopes, TimeProvider time, ILogger<ServerCertificates> logger)
{
    public const string Upload = "upload", Acme = "acme";
    private const string Key = "server.certificate";
    /// <summary>Ab so vielen Tagen vor dem Ende warnt Bastion bei einem Zertifikat, das es nicht selbst verlängert.</summary>
    public const int WarnDays = 30;

    /// <param name="Source">Leer = das bisherige aus dem Ordner oder das selbstsignierte.</param>
    /// <param name="Sealed">Zertifikat samt Schlüssel, verschlüsselt.</param>
    /// <param name="Pinned">Geräte brauchen den Fingerabdruck, weil sie der ausstellenden Stelle nicht von allein vertrauen.</param>
    /// <param name="Gap">Das Zwischenzertifikat fehlt.</param>
    public sealed record Entry(string Source, string Sealed, string Thumbprint, string Subject, List<string> Names, string Issuer, DateTimeOffset From, DateTimeOffset Until, bool Pinned, bool Gap, DateTimeOffset Added);
    /// <param name="Fields">Zugangsdaten für den DNS-Anbieter, verschlüsselt.</param>
    public sealed record Plan(List<string> Names, string Way, string Provider, string Fields);
    /// <param name="Turned">Es gibt ein vorheriges. <paramref name="Previous"/> ist dabei null, wenn es das bisherige war.</param>
    /// <param name="Account">Schlüssel des Kontos bei Let's Encrypt, verschlüsselt, davor die Adresse, zu der er gehört.</param>
    public sealed record Values(Entry? Active = null, Entry? Next = null, Entry? Previous = null, bool Turned = false, Plan? Plan = null, Dictionary<string, string>? Account = null, string Error = "", DateTimeOffset? Tried = null, int Failed = 0);

    /// <param name="Test">Probelauf gegen die Testumgebung, es entsteht kein brauchbares Zertifikat.</param>
    public sealed record Progress(IReadOnlyList<string> Steps, bool Running, string Error, bool Test, DateTimeOffset At);

    private readonly IDataProtector _seal = protection.CreateProtector("Bastion.ServerCertificate.v1");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Values _now = new();

    public Values Current => _now;
    public Progress? Run { get; private set; }
    /// <summary>Kümmert sich Bastion selbst um HTTPS? Sonst macht das der Reverse Proxy davor.</summary>
    public bool Enabled => provider.Enabled;
    public bool FromFile => provider.FromFile;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        try
        {
            if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json) _now = JsonSerializer.Deserialize<Values>(json) ?? new();
        }
        catch (JsonException) { }
        Apply();
    }

    private void Apply()
    {
        if (!provider.Enabled) return;
        if (_now.Active is not { } active) { provider.Use(null); return; }
        try { provider.Use(Open(active)); }
        // Lieber das bisherige zeigen als gar nicht erreichbar sein.
        catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException) { provider.Use(null); logger.LogError("Das Zertifikat aus den Einstellungen lässt sich nicht öffnen, Bastion nimmt das bisherige: {Message}", ex.Message); }
    }

    private CertificateProvider.Shown Open(Entry e)
    {
        var (leaf, chain) = CertificateReader.Unpack(_seal.Unprotect(Convert.FromBase64String(e.Sealed)));
        return new(leaf, chain, e.Pinned);
    }

    private async Task SaveAsync(BastionDbContext db, Values next, CancellationToken ct)
    {
        await Workflows.WorkflowInboxStore.WriteAsync(db, Key, JsonSerializer.Serialize(next), ct);
        _now = next;
    }

    private Entry Describe(string source, byte[] pfx)
    {
        var (leaf, chain) = CertificateReader.Unpack(pfx);
        using (leaf)
        {
            var (trusted, gap) = CertificateReader.Trust(leaf, chain);
            return new(source, Convert.ToBase64String(_seal.Protect(pfx)), leaf.GetCertHashString(HashAlgorithmName.SHA256), Clean(leaf.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false)), CertificateReader.NamesOf(leaf),
                Clean(leaf.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, true)), leaf.NotBefore.ToUniversalTime(), leaf.NotAfter.ToUniversalTime(), !trusted, gap, time.GetUtcNow());
        }
        static string Clean(string s) => s.Replace("\0", "");
    }

    /// <summary>Das Zertifikat, das ohne eine Wahl hier gilt.</summary>
    public Entry Standard()
    {
        var s = provider.Standard;
        return new("", "", s.Leaf.GetCertHashString(HashAlgorithmName.SHA256), s.Leaf.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false), CertificateReader.NamesOf(s.Leaf),
            s.Leaf.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, true), s.Leaf.NotBefore.ToUniversalTime(), s.Leaf.NotAfter.ToUniversalTime(), s.Pinned, false, DateTimeOffset.MinValue);
    }

    public Entry Shown => _now.Active ?? Standard();

    /// <summary>Adressen, unter denen Bastion erreichbar ist und die nicht im Zertifikat stehen.</summary>
    public IReadOnlyList<string> Uncovered(Entry e) => [.. Hosts.Where(h => !CertificateReader.Covers(e.Names, h))];

    /// <summary>Namen aus den Adressen von Bastion, die Hauptadresse zuerst.</summary>
    public IReadOnlyList<string> Hosts => [.. new[] { options.Value.PublicUrl, options.Value.SecondUrl }.Where(u => Uri.TryCreate(u, UriKind.Absolute, out _)).Select(u => new Uri(u!).IdnHost).Distinct()];

    /// <summary>
    /// Geräte, die nach dem Umstellen nicht mehr verbinden. Ein Agent mit festem Fingerabdruck nimmt kein anderes Zertifikat, und ohne ihn keins, dem das System nicht vertraut.
    /// Beides trifft nur Agents, die sich ein neues noch nicht nachweisen lassen können.
    /// </summary>
    public IQueryable<AgentEntity>? Lost(BastionDbContext db, Entry next)
        => provider.Enabled && next.Thumbprint != provider.Thumbprint && (provider.IsSelfSigned || next.Pinned) ? db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null) : null;

    public async Task<List<(Guid Id, string Name, string Customer, string Version, DateTimeOffset? Seen)>> LostAsync(BastionDbContext db, Entry next, CancellationToken ct)
    {
        if (Lost(db, next) is not { } all) return [];
        var rows = await all.OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, Customer = a.Site!.Customer!.Name, a.AgentVersion, a.LastSeenUtc }).ToListAsync(ct);
        return [.. rows.Where(a => !AgentFeatures.Supports(a.AgentVersion, AgentFeatures.CertificateMinVersion)).Select(a => (a.Id, a.Hostname, a.Customer ?? "", a.AgentVersion ?? "", (DateTimeOffset?)a.LastSeenUtc))];
    }

    // ---- Vormerken, umstellen, zurück ----

    /// <returns>Grund, warum es nicht geht.</returns>
    public async Task<string?> OfferAsync(BastionDbContext db, byte[] file, byte[]? key, string? password, CancellationToken ct)
    {
        var read = CertificateReader.Read(file, key, password);
        if (read.Pfx is not { } pfx) return read.Error;
        return await WithAsync(async () =>
        {
            var entry = Describe(Upload, pfx);
            if (entry.Thumbprint == Shown.Thumbprint) return "Dieses Zertifikat ist schon in Benutzung.";
            await SaveAsync(db, _now with { Next = entry }, ct);
            return null;
        }, ct);
    }

    public Task<string?> OfferStandardAsync(BastionDbContext db, CancellationToken ct) => WithAsync(async () =>
    {
        if (_now.Active is null) return "Das bisherige Zertifikat ist schon in Benutzung.";
        await SaveAsync(db, _now with { Next = Standard() }, ct);
        return null;
    }, ct);

    public Task<string?> DropAsync(BastionDbContext db, CancellationToken ct) => WithAsync(async () => { await SaveAsync(db, _now with { Next = null }, ct); return null; }, ct);

    public Task<string?> TakeAsync(BastionDbContext db, bool anyway, CancellationToken ct) => WithAsync(async () =>
    {
        if (_now.Next is not { } next) return "Es ist kein Zertifikat vorgemerkt.";
        if (next.Source.Length > 0 && next.Until <= time.GetUtcNow()) return "Das vorgemerkte Zertifikat ist inzwischen abgelaufen.";
        if (!anyway && await LostAsync(db, next, ct) is { Count: > 0 } lost) return $"Geräte, die danach nicht mehr verbinden würden: {lost.Count}. Aktualisiere dort zuerst den Agent, oder schalte „Trotzdem umstellen“ ein.";
        if (!anyway && Uncovered(next) is { Count: > 0 } open) return $"Das Zertifikat gilt nicht für {string.Join(", ", open)}. Soll es trotzdem gelten, schalte „Trotzdem umstellen“ ein.";
        await SaveAsync(db, _now with { Active = next.Source.Length == 0 ? null : next, Next = null, Previous = _now.Active, Turned = true, Error = "", Failed = 0 }, ct);
        Apply();
        return null;
    }, ct);

    public Task<string?> BackAsync(BastionDbContext db, CancellationToken ct) => WithAsync(async () =>
    {
        if (!_now.Turned) return "Es gibt kein vorheriges Zertifikat.";
        if (_now.Previous is { } p && p.Until <= time.GetUtcNow()) return "Das vorherige Zertifikat ist inzwischen abgelaufen.";
        await SaveAsync(db, _now with { Active = _now.Previous, Previous = _now.Active }, ct);
        Apply();
        return null;
    }, ct);

    private async Task<string?> WithAsync(Func<Task<string?>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return provider.Enabled ? await work() : "Bastion läuft ohne eigenes HTTPS. Das Zertifikat verwaltet der Reverse Proxy davor."; }
        finally { _gate.Release(); }
    }

    // ---- Let's Encrypt ----

    /// <summary>Prüft die Angaben und merkt sie sich. Leere Geheimnisse behalten den gespeicherten Wert.</summary>
    public async Task<string?> PlanAsync(BastionDbContext db, string? names, string way, string? providerKey, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        var idn = new IdnMapping();
        List<string> list = [];
        foreach (var raw in (names ?? "").Replace("\0", "").Split([',', ';', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var (wild, name) = raw.StartsWith("*.", StringComparison.Ordinal) ? ("*.", raw[2..]) : ("", raw);
            try { name = idn.GetAscii(name.TrimEnd('.')).ToLowerInvariant(); } catch (ArgumentException) { return $"„{raw}“ ist kein gültiger Name."; }
            if (System.Net.IPAddress.TryParse(name, out _)) return "Für eine IP-Adresse geht das hier nicht. Nimm einen Namen wie rmm.example.de.";
            if (name.Length > 200 || !name.Contains('.') || Uri.CheckHostName(name) != UriHostNameType.Dns || name.EndsWith(".local", StringComparison.Ordinal) || name.EndsWith(".lan", StringComparison.Ordinal) || name.EndsWith(".internal", StringComparison.Ordinal))
                return $"„{raw}“ ist kein Name aus dem öffentlichen DNS.";
            if (wild.Length > 0 && way != AcmeOrder.Dns) return "Einen Platzhalter wie *.example.de gibt es nur über DNS.";
            if (!list.Contains(wild + name)) list.Add(wild + name);
        }
        if (list.Count == 0) return "Gib mindestens einen Namen an.";
        if (list.Count > 20) return "Möglich sind bis zu 20 Namen.";
        if (way is not (AcmeOrder.Http or AcmeOrder.Dns)) return "Diesen Weg gibt es nicht.";
        var kept = new Dictionary<string, string>();
        if (way == AcmeOrder.Dns)
        {
            if (DnsProvider.Find(providerKey) is not { } p) return "Wähle einen DNS-Anbieter.";
            var old = _now.Plan is { } before && before.Provider == p.Key ? Fields(before) : [];
            foreach (var f in p.Fields)
            {
                var value = (fields.GetValueOrDefault(f.Key) ?? "").Replace("\0", "").Trim();
                if (value.Length == 0 && f.Secret) value = old.GetValueOrDefault(f.Key) ?? "";
                if (value.Length == 0 && f.Needed) return $"„{f.Label}“ fehlt.";
                if (value.Length > 2000 || value.Any(char.IsControl)) return $"„{f.Label}“ stimmt nicht.";
                if (f.Key == "url" && !(Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")) return "Die Adresse muss mit https:// beginnen.";
                kept[f.Key] = value;
            }
        }
        return await WithAsync(async () =>
        {
            await SaveAsync(db, _now with { Plan = new(list, way, way == AcmeOrder.Dns ? providerKey! : "", Convert.ToBase64String(_seal.Protect(JsonSerializer.SerializeToUtf8Bytes(kept)))), Error = "", Failed = 0 }, ct);
            return null;
        }, ct);
    }

    private Dictionary<string, string> Fields(Plan plan)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(_seal.Unprotect(Convert.FromBase64String(plan.Fields))) ?? []; }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return []; }
    }

    /// <summary>Was von den Zugangsdaten gezeigt werden darf. Bei Geheimnissen nur, ob es eins gibt.</summary>
    public IReadOnlyDictionary<string, string> Open()
        => _now.Plan is { } plan && DnsProvider.Find(plan.Provider) is { } p ? Fields(plan).Where(f => f.Value.Length > 0).ToDictionary(f => f.Key, f => p.Fields.FirstOrDefault(x => x.Key == f.Key)?.Secret == false ? f.Value : "•") : new Dictionary<string, string>();

    /// <summary>Startet im Hintergrund, die Seite zeigt den Fortschritt.</summary>
    public string? Start(bool test)
    {
        if (!provider.Enabled) return "Bastion läuft ohne eigenes HTTPS. Das Zertifikat verwaltet der Reverse Proxy davor.";
        if (_now.Plan is null) return "Trage zuerst die Angaben für Let's Encrypt ein.";
        lock (_stop)
        {
            if (Run is { Running: true }) return "Bastion holt gerade schon ein Zertifikat.";
            Run = new([], true, "", test, time.GetUtcNow());
        }
        _ = Task.Run(() => ObtainAsync(test, false));
        return null;
    }

    private Uri DirectoryOf(bool test) => options.Value.AcmeDirectory is { Length: > 0 } own ? new(own) : test ? Certes.Acme.WellKnownServers.LetsEncryptStagingV2 : Certes.Acme.WellKnownServers.LetsEncryptV2;

    private async Task ObtainAsync(bool test, bool renew)
    {
        var steps = new List<string>();
        void Step(string text) { lock (steps) steps.Add(text); Run = new([.. steps], true, "", test, time.GetUtcNow()); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(TimeSpan.FromMinutes(45));
        var error = "";
        try
        {
            var plan = _now.Plan!;
            var directory = DirectoryOf(test);
            var account = _now.Account?.GetValueOrDefault(directory.AbsoluteUri) is { } sealedKey ? System.Text.Encoding.UTF8.GetString(_seal.Unprotect(Convert.FromBase64String(sealedKey))) : null;
            var got = await orders.RunAsync(new(directory, account, plan.Names, plan.Way, DnsProvider.Find(plan.Provider), Fields(plan)), Step, limit.Token);
            await _gate.WaitAsync(limit.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var next = _now with { Account = new(_now.Account ?? []) { [directory.AbsoluteUri] = Convert.ToBase64String(_seal.Protect(System.Text.Encoding.UTF8.GetBytes(got.Account))) }, Error = "", Failed = 0, Tried = time.GetUtcNow() };
                if (!test)
                {
                    var entry = Describe(Acme, got.Pfx);
                    // Eine Verlängerung gilt sofort. Das erste sieht sich vorher jemand an.
                    next = renew && _now.Active?.Source == Acme ? next with { Active = entry } : next with { Next = entry };
                }
                await SaveAsync(db, next, limit.Token);
                if (renew && !test)
                {
                    Apply();
                    var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
                    await audit.WriteAsync("settings.certificate", null, $"Let's Encrypt, verlängert bis {_now.Active?.Until.ToLocalTime():dd.MM.yyyy}", CancellationToken.None);
                }
            }
            finally { _gate.Release(); }
            Step(test ? "Der Probelauf hat geklappt" : renew ? "Verlängert" : "Fertig, das Zertifikat ist vorgemerkt");
        }
        catch (AcmeException ex) { error = ex.Message; }
        catch (OperationCanceledException) { error = _stop.IsCancellationRequested ? "Abgebrochen, weil Bastion endet." : "Das hat zu lange gedauert."; }
        catch (Exception ex) { logger.LogError(ex, "Zertifikat von Let's Encrypt nicht geholt"); error = "Dabei ist ein Fehler passiert. Er steht unter „Fehler“ im Protokoll."; }
        Run = new([.. steps], false, error, test, time.GetUtcNow());
        if (error.Length == 0 || _stop.IsCancellationRequested) return;
        logger.LogWarning("Let's Encrypt: {Error}", error);
        if (test) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await _gate.WaitAsync();
            try { await SaveAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), _now with { Error = error, Failed = _now.Failed + 1, Tried = time.GetUtcNow() }, default); }
            finally { _gate.Release(); }
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException) { logger.LogWarning("Stand des Zertifikats nicht gespeichert: {Message}", ex.Message); }
    }

    /// <summary>Verlängert, sobald ein Drittel der Laufzeit übrig ist. Nach einem Fehler wartet Bastion immer länger, denn Let's Encrypt lässt nur wenige Fehlversuche zu.</summary>
    internal static bool Due(Values v, DateTimeOffset now)
        => v is { Active: { Source: Acme } a, Plan: not null } && now >= a.Until - (a.Until - a.From) / 3 && (v.Failed == 0 || v.Tried is not { } tried || now - tried >= TimeSpan.FromHours(Math.Min(24, 3 << Math.Min(v.Failed - 1, 3))));

    public async Task RenewAsync()
    {
        if (!provider.Enabled || !Due(_now, time.GetUtcNow())) return;
        lock (_stop)
        {
            if (Run is { Running: true }) return;
            Run = new([], true, "", false, time.GetUtcNow());
        }
        await ObtainAsync(false, true);
    }

    public void Stop() => _stop.Cancel();

    // ---- Warnen und nachweisen ----

    /// <summary>Was an dem Zertifikat gerade nicht stimmt: läuft ab oder ließ sich nicht verlängern. null = alles gut.</summary>
    public (short Level, string Title, string Detail)? Trouble()
    {
        if (!provider.Enabled) return null;
        var (now, e) = (time.GetUtcNow(), Shown);
        var days = (int)Math.Floor((e.Until - now).TotalDays);
        var name = e.Names.FirstOrDefault() ?? e.Subject;
        if (e.Source == Acme && _now.Failed > 0) return (days < 7 ? (short)2 : (short)1, "Zertifikat von Bastion nicht verlängert", $"{name}, gültig bis {e.Until.ToLocalTime():dd.MM.yyyy}\n{_now.Error}");
        if (e.Source != Acme && days < WarnDays) return (days < 7 ? (short)2 : (short)1, days < 0 ? "Zertifikat von Bastion ist abgelaufen" : days == 0 ? "Zertifikat von Bastion läuft heute ab" : days == 1 ? "Zertifikat von Bastion läuft morgen ab" : $"Zertifikat von Bastion läuft in {days} Tagen ab", $"{name}, gültig bis {e.Until.ToLocalTime():dd.MM.yyyy}");
        return null;
    }

    public IEnumerable<NotifyIncident> Due()
    {
        if (Trouble() is not { } t) yield break;
        var key = NotifyPlan.Key($"server-certificate:{Shown.Thumbprint}");
        yield return new(NotifyEvents.Certificate, key, key, t.Level, t.Title, t.Detail, _now.Failed > 0 && _now.Tried is { } tried ? tried : Shown.Until.AddDays(-WarnDays) is var from && from < time.GetUtcNow() ? from : time.GetUtcNow(), true);
    }

    /// <summary>Zeigt Agents und Bastion Connect, dass das Zertifikat zu diesem Server gehört, siehe <see cref="ServerCertificateProof"/>.</summary>
    public static IResult ProofEndpoint(string? nonce, CertificateProvider certificates, UpdateSigningKey key, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        return certificates.Enabled && key.IsLoaded && ServerProof.IsNonce(nonce) ? Results.Text(key.SignCertificate(nonce!, certificates.Thumbprint)) : Results.NotFound();
    }
}

/// <summary>Verlängert Zertifikate von Let's Encrypt.</summary>
public sealed class CertificateRenewal(ServerCertificates certificates, ILogger<CertificateRenewal> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var _ = stoppingToken.Register(certificates.Stop);
        try
        {
            for (var wait = TimeSpan.FromMinutes(2); ; wait = TimeSpan.FromMinutes(50 + Random.Shared.Next(20)))
            {
                await Task.Delay(wait, stoppingToken);
                try { await certificates.RenewAsync(); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Verlängerung des Zertifikats: {Message}", ex.Message); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
