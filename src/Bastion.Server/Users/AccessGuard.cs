using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Geo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Users;

/// <summary>Warum eine Adresse nicht hineinkommt.</summary>
/// <param name="Block">Eintrag der Sperrliste, wenn er der Grund ist.</param>
public sealed record AccessDenial(string Kind, string Reason, IpBlock? Block = null)
{
    public const string Listed = "listed", Country = "country", NotAllowed = "only";
}

/// <summary>Ein Eintrag der Sperrliste im Speicher. Die Treffer schreibt <see cref="AccessGuardService"/> gesammelt in die Datenbank.</summary>
public sealed class IpBlock(IpBlockEntity row, AccessEntry entry)
{
    internal long Fresh;
    private long _last = row.LastHitUtc?.UtcTicks ?? 0;

    public Guid Id { get; } = row.Id;
    public AccessEntry Entry { get; } = entry;
    public string Note { get; } = row.Note;
    public string By { get; } = row.By;
    public bool Auto { get; } = row.Auto;
    public DateTimeOffset CreatedUtc { get; } = row.CreatedUtc;
    public DateTimeOffset? UntilUtc { get; } = row.UntilUtc;
    internal long Stored { get; set; } = row.Hits;
    public long Hits => Stored + Interlocked.Read(ref Fresh);
    public DateTimeOffset? LastHitUtc => Interlocked.Read(ref _last) is > 0 and var t ? new(t, TimeSpan.Zero) : null;

    internal void Hit(DateTimeOffset now) { Interlocked.Increment(ref Fresh); Interlocked.Exchange(ref _last, now.UtcTicks); }
}

/// <summary>
/// Entscheidet bei jeder Anfrage, ob ihre Adresse an die Weboberfläche darf (ab 0.89.0). Alles liegt im Speicher, die Datenbank wird dafür nie gefragt.
/// Agents, ihre Downloads und Installationen sind ausgenommen (<see cref="IsForDevices"/>): Geräte stehen überall und sollen nie an einer Länderregel scheitern.
/// </summary>
public sealed partial class AccessGuard(GeoData geo, IOptions<BastionOptions> options, DemoMode demo, TimeProvider time, ILogger<AccessGuard> logger)
{
    private const string Key = "signin.access";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5), Again = TimeSpan.FromMinutes(1), Patience = TimeSpan.FromSeconds(3);

    public sealed record HostState(IReadOnlyList<IPAddress> Addresses, string? Error, DateTimeOffset At);

    private readonly ConcurrentDictionary<string, HostState> _hosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> _failures = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writing = new(1, 1);
    private volatile AccessRules _rules = new();
    private volatile AccessEntry[] _allowed = [];
    private volatile IpBlock[] _blocks = [];
    private long _byCountry, _byList;

    /// <summary>Land einer Adresse, in Tests austauschbar.</summary>
    internal Func<IPAddress, string?> Country { get; init; } = geo.CountryOf;
    internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = Dns.GetHostAddressesAsync;

    public AccessRules Rules => _rules;
    public IReadOnlyList<IpBlock> Blocks => [.. _blocks.Where(b => Active(b))];
    /// <summary>Notausgang: <c>BASTION_ACCESS_RULES=off</c>. Die Regeln bleiben gespeichert, gelten aber nicht.</summary>
    public bool Off => demo.Enabled || options.Value.AccessRulesOff;
    /// <summary>Seit dem Start abgewiesene Anfragen, nach Länderregel und nach „nur Erlaubt-Liste“.</summary>
    public (long Country, long List) Turned => (Interlocked.Read(ref _byCountry), Interlocked.Read(ref _byList));
    public HostState? HostOf(string host) => _hosts.GetValueOrDefault(host);

    // ---- Prüfen ----
    [GeneratedRegex(@"^/relay/[^/]+/agent/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AgentRelay();
    private static readonly string[] Devices = ["/api/agent", "/hubs", "/download/agent", "/install", "/uninstall", "/healthz"];

    /// <summary>Wege, die nur Agents, Installationen und die Zustandsprüfung von Docker benutzen. Sie prüfen ihre eigenen Schlüssel.</summary>
    public static bool IsForDevices(PathString path) => Devices.Any(d => path.StartsWithSegments(d)) || AgentRelay().IsMatch(path.Value ?? "");

    private bool Active(IpBlock b) => b.UntilUtc is not { } until || until > time.GetUtcNow();

    private bool Matches(AccessEntry entry, IPAddress ip)
        => entry.Net is { } net ? net.Contains(ip) : entry.Host is { } host && _hosts.TryGetValue(host, out var state) && state.Addresses.Contains(ip);

    /// <returns>null = darf hinein.</returns>
    public AccessDenial? Check(IPAddress? ip) => Off ? null : Check(ip, _rules, _allowed, _blocks);

    private AccessDenial? Check(IPAddress? address, AccessRules rules, AccessEntry[] allowed, IEnumerable<IpBlock> blocks)
    {
        if (address is null) return null;
        var ip = AccessEntry.Plain(address);
        // Der Container selbst, etwa seine Zustandsprüfung.
        if (IPAddress.IsLoopback(ip)) return null;
        var welcome = allowed.Any(a => Matches(a, ip));
        // Eine Sperre von Hand geht vor. Eine automatische nicht: Wer seine Adresse in die Erlaubt-Liste einträgt, soll nicht noch warten müssen.
        foreach (var b in blocks)
            if (!(b.Auto && welcome) && Matches(b.Entry, ip) && Active(b)) return new(AccessDenial.Listed, b.Auto ? "zu viele fehlgeschlagene Anmeldungen" : "Sperrliste", b);
        if (welcome) return null;
        if (rules.OnlyAllowed) return new(AccessDenial.NotAllowed, "nicht in der Erlaubt-Liste");
        if (rules.CountryMode == AccessRules.Off || AccessEntry.IsLocal(ip)) return null;
        // Kennt die Datenbank das Land nicht oder fehlt sie noch, gilt die Regel nicht. Sonst käme nach einem Fehler beim Laden niemand mehr hinein.
        if (Country(ip) is not { } code) return null;
        return rules.Countries.Contains(code) == (rules.CountryMode == AccessRules.Allow) ? null : new(AccessDenial.Country, $"Land: {GeoCountries.Name(code)}");
    }

    private AccessDenial? Deny(HttpContext http)
    {
        if (IsForDevices(http.Request.Path) || Check(http.Connection.RemoteIpAddress) is not { } denial) return null;
        denial.Block?.Hit(time.GetUtcNow());
        if (denial.Kind == AccessDenial.Country) Interlocked.Increment(ref _byCountry);
        else if (denial.Kind == AccessDenial.NotAllowed) Interlocked.Increment(ref _byList);
        return denial;
    }

    /// <summary>Land zu einer Adresse, für die Anzeige.</summary>
    /// <param name="stored">Was beim Speichern bekannt war, geht vor.</param>
    public (string? Code, string Text) PlaceOf(string? address, string? stored = null)
    {
        if (!IPAddress.TryParse(address, out var ip)) return (null, "");
        if (AccessEntry.IsLocal(ip)) return (null, "Lokales Netz");
        return (stored ?? Country(AccessEntry.Plain(ip))) is { } code ? (code, GeoCountries.Local(code)) : (null, "");
    }

    // ---- Fehlversuche ----
    /// <summary>Zählt eine fehlgeschlagene Anmeldung.</summary>
    /// <returns>Adresse, die jetzt gesperrt werden muss; null = noch nicht oder nie.</returns>
    internal AccessEntry? Failed(IPAddress? address)
    {
        var rules = _rules;
        if (Off || rules.Attempts == 0 || address is null) return null;
        var ip = AccessEntry.Plain(address);
        if (IPAddress.IsLoopback(ip) || rules.SkipLocal && AccessEntry.IsLocal(ip) || _allowed.Any(a => Matches(a, ip))) return null;
        var (line, now) = (AccessEntry.LineOf(ip), time.GetUtcNow());
        lock (_failures)
        {
            if (_failures.Count > 10_000) Forget(now);
            if (!_failures.TryGetValue(line.Text, out var times)) _failures[line.Text] = times = [];
            times.RemoveAll(t => now - t > TimeSpan.FromMinutes(rules.Window));
            times.Add(now);
            if (times.Count < rules.Attempts) return null;
            _failures.Remove(line.Text);
            return line;
        }
    }

    private void Forget(DateTimeOffset now)
    {
        var window = TimeSpan.FromMinutes(_rules.Window);
        foreach (var old in _failures.Where(f => f.Value.TrueForAll(t => now - t > window)).Select(f => f.Key).ToList()) _failures.Remove(old);
    }

    // ---- Hostnamen ----
    /// <summary>Hostnamen im Hintergrund auflösen, damit keine Anfrage auf den DNS wartet. Antwortet er nicht, gilt der letzte Stand weiter.</summary>
    internal async Task ResolveAsync(IEnumerable<AccessEntry> entries, CancellationToken ct, bool all = false)
    {
        var now = time.GetUtcNow();
        await Parallel.ForEachAsync(entries.Select(e => e.Host).OfType<string>().Distinct().Where(h => all || !_hosts.TryGetValue(h, out var s) || now - s.At >= (s.Error is null ? Fresh : Again)),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (host, stop) =>
            {
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    limit.CancelAfter(Patience);
                    var found = await Resolve(host, limit.Token).WaitAsync(Patience, stop);
                    _hosts[host] = new([.. found.Select(AccessEntry.Plain).Distinct()], null, time.GetUtcNow());
                }
                catch (Exception ex) when (ex is SocketException or TimeoutException or ArgumentException || ex is OperationCanceledException && !stop.IsCancellationRequested)
                {
                    _hosts[host] = new(_hosts.GetValueOrDefault(host)?.Addresses ?? [], ex is SocketException ? "Den Namen kennt der DNS nicht oder er ist nicht erreichbar." : "Der DNS antwortet nicht.", time.GetUtcNow());
                }
            });
    }

    internal IEnumerable<AccessEntry> Entries => _allowed.Concat(_blocks.Select(b => b.Entry));

    // ---- Speichern ----
    private static AccessEntry[] Allowed(AccessRules rules) => [.. AccessRules.Lines(rules.AllowList).Select(AccessEntry.Parse).OfType<AccessEntry>()];

    /// <summary>Sperrliste ohne Datenbank, für Tests.</summary>
    internal IpBlock[] Listed { set => _blocks = value; }

    internal void Use(AccessRules rules)
    {
        _allowed = Allowed(rules);
        _rules = rules;
        geo.CountryRule = rules.CountryMode != AccessRules.Off;
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rules = new AccessRules();
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json) rules = JsonSerializer.Deserialize<AccessRules>(json) ?? rules; }
        catch (JsonException ex) { logger.LogWarning("Zugriffsregeln nicht lesbar, es gelten die Vorgaben: {Message}", ex.Message); }
        Use(rules);
        await ReloadBlocksAsync(db, ct);
        if (Off && !demo.Enabled) logger.LogWarning("Die Zugriffsregeln sind mit BASTION_ACCESS_RULES=off abgeschaltet.");
        else await ResolveAsync(Entries, ct, all: true);
    }

    private async Task ReloadBlocksAsync(BastionDbContext db, CancellationToken ct)
        => _blocks = [.. (await db.IpBlocks.AsNoTracking().ToListAsync(ct)).Select(r => AccessEntry.Parse(r.Address) is { } e ? new IpBlock(r, e) : null).OfType<IpBlock>()];

    public const string SelfLock = "Nicht gespeichert: Damit würdest du dich selbst aussperren";

    /// <summary>Speichert neue Regeln, außer sie würden den Benutzer aussperren, der sie gerade ändert.</summary>
    /// <returns>Fehlermeldung oder null.</returns>
    public async Task<string?> SaveAsync(BastionDbContext db, AccessRules wanted, IPAddress? own, CancellationToken ct)
    {
        var (rules, error) = wanted.Checked();
        if (rules is null) return error;
        var allowed = Allowed(rules);
        await ResolveAsync(allowed, ct);
        if (Check(own, rules, allowed, _blocks) is { } denial) return $"{SelfLock} (deine Adresse {AccessEntry.Plain(own!)}, {denial.Reason}).";
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = rules.Json();
        await db.SaveChangesAsync(ct);
        Use(rules);
        return null;
    }

    /// <summary>Sperrt eine Adresse, ein Netz oder einen Hostnamen. Steht der Eintrag schon in der Liste, gilt die neue Frist.</summary>
    /// <param name="minutes">0 = dauerhaft</param>
    /// <param name="own">Adresse dessen, der sperrt; null = Bastion selbst.</param>
    public async Task<(IpBlock? Block, string? Error)> BlockAsync(BastionDbContext db, string? address, string note, int minutes, string by, bool auto, IPAddress? own, CancellationToken ct)
    {
        if (AccessEntry.Parse(address) is not { } entry) return (null, "Das ist weder IP-Adresse noch Netz noch Hostname.");
        if (minutes is < 0 or > AccessRules.MaxMinutes) return (null, "Diese Dauer geht nicht.");
        await ResolveAsync([entry], ct);
        if (own is not null)
        {
            var ip = AccessEntry.Plain(own);
            if (Matches(entry, ip)) return (null, $"Nicht gesperrt: Das ist deine eigene Adresse ({ip}).");
        }
        await _writing.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var row = await db.IpBlocks.FirstOrDefaultAsync(b => b.Address == entry.Text, ct);
            // Eine Sperre von Hand soll eine automatische nicht verkürzen.
            if (auto && row is { Auto: false } && (row.UntilUtc is null || row.UntilUtc > now)) return (null, null);
            if (row is null) db.IpBlocks.Add(row = new IpBlockEntity { Id = Guid.NewGuid(), Address = entry.Text });
            (row.Note, row.By, row.Auto, row.CreatedUtc, row.UntilUtc) = (Customers.Validation.Clean(note, 200), by.Length > 64 ? by[..64] : by, auto, now, minutes == 0 ? null : now.AddMinutes(minutes));
            await db.SaveChangesAsync(ct);
            var block = new IpBlock(row, entry);
            _blocks = [.. _blocks.Where(b => b.Entry.Text != entry.Text), block];
            return (block, null);
        }
        finally { _writing.Release(); }
    }

    public async Task<string?> UnblockAsync(BastionDbContext db, Guid id, CancellationToken ct)
    {
        await _writing.WaitAsync(ct);
        try
        {
            var gone = _blocks.FirstOrDefault(b => b.Id == id);
            await db.IpBlocks.Where(b => b.Id == id).ExecuteDeleteAsync(ct);
            _blocks = [.. _blocks.Where(b => b.Id != id)];
            return gone?.Entry.Text;
        }
        finally { _writing.Release(); }
    }

    /// <summary>Beendet Anmeldungen, deren Adresse nicht mehr hineindarf, samt ihren offenen Fernwartungen.</summary>
    public async Task<int> EndSessionsAsync(LoginSessions sessions, Guid? except, AuditLog audit)
    {
        var n = 0;
        foreach (var s in sessions.Open().Where(s => s.Id != except))
            if (IPAddress.TryParse(s.Ip, out var ip) && Check(ip) is not null) { await SignOutWatcher.EndAsync(sessions, s, SignOutReasons.Blocked, audit); n++; }
        return n;
    }

    /// <summary>Treffer sichern, Abgelaufenes löschen, Hostnamen auffrischen.</summary>
    internal async Task TickAsync(BastionDbContext db, CancellationToken ct)
    {
        await _writing.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            foreach (var b in _blocks)
            {
                if (Interlocked.Exchange(ref b.Fresh, 0) is not (> 0 and var fresh)) continue;
                b.Stored += fresh;
                var (hits, last) = (b.Stored, b.LastHitUtc);
                await db.IpBlocks.Where(r => r.Id == b.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Hits, hits).SetProperty(r => r.LastHitUtc, last), ct);
            }
            if (_blocks.Any(b => !Active(b)))
            {
                await db.IpBlocks.Where(b => b.UntilUtc != null && b.UntilUtc <= now).ExecuteDeleteAsync(ct);
                _blocks = [.. _blocks.Where(Active)];
            }
            lock (_failures) Forget(now);
        }
        finally { _writing.Release(); }
        await ResolveAsync(Entries, ct);
    }

    // ---- Antwort ----
    private readonly ConcurrentDictionary<string, DateTimeOffset> _noted = new(StringComparer.Ordinal);

    /// <summary>Gehört direkt hinter die Auswertung des Reverse Proxys: Vorher steht dessen Adresse da, nachher wäre schon etwas ausgeliefert.</summary>
    public static void Use(WebApplication app)
    {
        var guard = app.Services.GetRequiredService<AccessGuard>();
        app.Use(async (http, next) =>
        {
            if (guard.Deny(http) is not { } denial) { await next(); return; }
            await guard.RefuseAsync(http, denial);
        });
    }

    private async Task RefuseAsync(HttpContext http, AccessDenial denial)
    {
        var ip = AccessEntry.Plain(http.Connection.RemoteIpAddress!).ToString();
        // Wer gesperrt weiter Kennwörter schickt, steht im Anmeldeverlauf, aber höchstens alle zehn Minuten: Ein Angriff soll ihn nicht füllen.
        if (HttpMethods.IsPost(http.Request.Method) && http.Request.Path.StartsWithSegments("/login") && Note(ip))
            await http.RequestServices.GetRequiredService<LoginLog>().BlockedAsync(denial.Reason);
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal)) return;
        var speech = http.RequestServices.GetRequiredService<LanguageStore>().For(http);
        Texts.Current = speech;
        string T(string text) => WebUtility.HtmlEncode(Texts.Say(text));
        var reason = denial.Kind == AccessDenial.Country ? $"{T("Land")}: {WebUtility.HtmlEncode(PlaceOf(ip).Text)}" : T(denial.Reason);
        var until = denial.Block?.UntilUtc is { } end ? $"<p>{T($"Gesperrt bis {end.ToLocalTime():dd.MM.yyyy HH:mm}.")}</p>" : "";
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
        await http.Response.WriteAsync($$"""
            <!DOCTYPE html><html lang="{{speech.Language.Code}}"><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><meta name="robots" content="noindex" /><title>{{T("Zugriff gesperrt")}}</title>
            <style>:root{color-scheme:light dark}body{margin:0;min-height:100vh;display:grid;place-items:center;font:15px/1.5 system-ui,sans-serif;background:light-dark(#f4f6f9,#0f141b);color:light-dark(#17202b,#e6ebf2)}main{max-width:26rem;margin:1rem;padding:1.5rem;border:1px solid light-dark(#dde3ea,#263140);border-radius:12px;background:light-dark(#fff,#161d27)}h1{margin:0 0 .5rem;font-size:1.25rem}p{margin:.5rem 0}code{font-family:ui-monospace,monospace}</style></head>
            <body><main><h1>{{T("Zugriff gesperrt")}}</h1><p>{{T("Von deiner Adresse ist kein Zugriff erlaubt.")}}</p><p><code>{{WebUtility.HtmlEncode(ip)}}</code> · {{reason}}</p>{{until}}</main></body></html>
            """, http.RequestAborted);
    }

    private bool Note(string ip)
    {
        var now = time.GetUtcNow();
        if (_noted.Count > 5000) _noted.Clear();
        if (_noted.TryGetValue(ip, out var last) && now - last < TimeSpan.FromMinutes(10)) return false;
        _noted[ip] = now;
        return true;
    }
}

/// <summary>Hält Sperrliste und Hostnamen im Hintergrund aktuell und verschickt gesammelte Meldungen.</summary>
public sealed class AccessGuardService(AccessGuard guard, LoginAlerts alerts, IServiceScopeFactory scopes, ILogger<AccessGuardService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                alerts.Flush();
                await using var scope = scopes.CreateAsyncScope();
                await guard.TickAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Zugriffsregeln: Auffrischen fehlgeschlagen"); }
        }
    }
}
