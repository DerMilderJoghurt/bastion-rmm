using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>
/// Verbundene Microsoft 365 der Kunden (ab 0.115.0): verbinden, trennen und in der eingestellten Zeit neu lesen. Nach jedem Lesen messen die Checks.
/// Ein Bereich, der nicht geht, hält die anderen nicht auf und behält seinen letzten Stand.
/// </summary>
public sealed class M365Tenants(IServiceScopeFactory scopes, MicrosoftSetup setup, M365Client client, M365Reader reader, CheckService checks, ServerCheckService server, DemoMode demo, TimeProvider time, ILogger<M365Tenants> logger) : BackgroundService
{
    public const string AppName = "Bastion RMM (nur lesen)";
    public const int MaxPerCustomer = 20;
    public static readonly IReadOnlyList<int> Intervals = [1, 3, 6, 12, 24];
    private const int Parallel = 3;
    /// <summary>Störungen ändern sich schneller als alles andere und kosten fast nichts.</summary>
    private static readonly TimeSpan HealthEvery = TimeSpan.FromMinutes(30);
    /// <summary>Neue Rechte gelten bei Microsoft nicht sofort. In der ersten Stunde nach dem Verbinden versucht es Bastion deshalb öfter.</summary>
    internal static readonly TimeSpan Settling = TimeSpan.FromHours(1);
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(5);

    private readonly Channel<(Guid Id, string? Area)> _due = Channel.CreateUnbounded<(Guid, string?)>();
    private readonly ConcurrentDictionary<Guid, string> _running = new();
    private readonly ConcurrentDictionary<Guid, byte> _waiting = new();
    /// <summary>Hier fehlten beim letzten Lesen noch Rechte.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _lacking = new();
    private sealed record Pending(Guid Customer, Guid? Tenant, bool Exchange);
    private readonly ConcurrentDictionary<Guid, Pending> _open = new();
    private static string Key(Guid user) => $"m365:{user:N}";

    /// <summary>Was gerade gelesen wird. Leer = wartet noch, null = nichts.</summary>
    public string? Reading(Guid tenant) => _running.TryGetValue(tenant, out var area) ? area : _waiting.ContainsKey(tenant) ? "" : null;

    public static IQueryable<M365TenantEntity> Filter(IQueryable<M365TenantEntity> query, EffectiveAccess access, string permission = Permissions.M365View)
    {
        if (!access.HasAny(Permissions.M365View)) return query.Where(t => false);
        foreach (var right in new[] { Permissions.M365View, permission }.Distinct())
            if (access.CustomerIds(right) is { } allowed) { var ids = allowed.ToList(); query = query.Where(t => ids.Contains(t.CustomerId)); }
        return query;
    }

    // ---- Verbinden ----

    /// <param name="tenant">Dieses erneuern, null = ein weiteres verbinden.</param>
    /// <param name="exchange">Auch Weiterleitungen lesen, die direkt am Postfach stehen.</param>
    public async Task<(string Code, string Address, DateTimeOffset Until)> StartAsync(Guid user, Guid customer, Guid? tenant, bool exchange, CancellationToken ct)
    {
        _open[user] = new(customer, tenant, exchange);
        return await setup.StartAsync(Key(user), role: exchange, ct);
    }

    public void Stop(Guid user) { setup.Stop(Key(user)); _open.TryRemove(user, out _); }

    /// <param name="New">Gab es hier noch nicht.</param>
    public sealed record Connected(M365TenantEntity Tenant, bool New, string Account, string? Note);

    /// <returns>null = der Administrator hat sich noch nicht angemeldet.</returns>
    public async Task<Connected?> PollAsync(Guid user, string by, BastionDbContext db, CancellationToken ct)
    {
        if (!_open.TryGetValue(user, out var wish)) throw new MicrosoftSetupException("Diese Anmeldung läuft nicht mehr. Fang noch einmal an.");
        if (await setup.PollAsync(Key(user), ct) is not { } admin) return null;
        _open.TryRemove(user, out _);
        var directory = admin.Tenant.ToLowerInvariant();
        var known = await PlaceAsync(db, wish.Customer, wish.Tenant, directory, CancellationToken.None);
        M365TenantEntity? saved = null;
        var ready = await setup.SetUpAsync(admin, new(AppName, "Von Bastion RMM angelegt. Liest Benutzer, Lizenzen, Postfachgrößen, Geräte und Sicherheit, ändert nichts und liest keine E-Mails oder Dateien.", M365Reader.Permissions(wish.Exchange),
            known?.Service.Length > 0 ? known.App : null, wish.Exchange ? M365Reader.GlobalReader : null), async app =>
                saved = await SaveAsync(db, wish.Customer, known, directory, app.App, app.Service, Notifier.CertificateMark + app.Pfx, DateOnly.FromDateTime(app.Until.UtcDateTime), wish.Exchange, admin.Account, by));
        var exchange = ready.Missing.Any(m => m is M365Reader.ExchangeRight or M365Reader.GlobalReader);
        return new(saved!, known is null, admin.Account, exchange ? "Die Weiterleitungen am Postfach kann Bastion nicht lesen, weil Microsoft das Recht dafür nicht vergeben hat. Alles andere geht." : null);
    }

    /// <summary>Weg von Hand, wenn der Kunde die Anmeldung mit Code sperrt: Verzeichnis, Anwendung und Geheimnis eintragen. Bastion prüft die Anmeldung, bevor es speichert.</summary>
    public async Task<Connected> ByHandAsync(BastionDbContext db, Guid customer, Guid? tenant, string? directory, string? app, string? secret, DateOnly? until, bool exchange, string by, CancellationToken ct)
    {
        if (!Guid.TryParse(directory?.Trim(), out var place) || !Guid.TryParse(app?.Trim(), out var id)) throw new MicrosoftSetupException("Verzeichnis-ID und Anwendungs-ID sehen so aus: 00000000-0000-0000-0000-000000000000. Beide stehen in Entra auf der Übersicht der Anwendung.");
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 500) throw new MicrosoftSetupException("Trage den Wert des Geheimnisses ein, nicht seine ID.");
        var known = await PlaceAsync(db, customer, tenant, place.ToString(), ct);
        M365TenantEntity probe = new() { Id = Guid.NewGuid(), Directory = place.ToString(), App = id.ToString(), Secret = client.Seal(secret.Trim()) };
        try { await client.TokenAsync(probe, false, ct); }
        catch (M365Exception e) { throw new MicrosoftSetupException(e.Message); }
        finally { client.Forget(probe.Id); }
        return new(await SaveAsync(db, customer, known, place.ToString(), id.ToString(), "", secret.Trim(), until, exchange, "", by), known is null, "", null);
    }

    /// <summary>Darf dieses Verzeichnis hierher?</summary>
    /// <returns>Schon vorhanden, dann wird es erneuert.</returns>
    private static async Task<M365TenantEntity?> PlaceAsync(BastionDbContext db, Guid customer, Guid? tenant, string directory, CancellationToken ct)
    {
        var same = await db.M365Tenants.FirstOrDefaultAsync(t => t.Directory == directory, ct);
        if (same is not null && same.CustomerId != customer) throw new MicrosoftSetupException("Dieses Microsoft 365 ist schon bei einem anderen Kunden verbunden.");
        if (tenant is { } wanted && same?.Id != wanted) throw new MicrosoftSetupException("Das ist ein anderes Microsoft 365. Zum Erneuern melde dich mit einem Konto des bisherigen an. Ein weiteres verbindest du beim Kunden.");
        if (same is null && await db.M365Tenants.CountAsync(t => t.CustomerId == customer, ct) >= MaxPerCustomer) throw new MicrosoftSetupException($"Mehr als {MaxPerCustomer} Microsoft 365 gehen bei einem Kunden nicht.");
        return same;
    }

    private async Task<M365TenantEntity> SaveAsync(BastionDbContext db, Guid customer, M365TenantEntity? known, string directory, string app, string service, string secret, DateOnly? until, bool exchange, string account, string by)
    {
        var now = time.GetUtcNow();
        var t = known ?? new() { Id = Guid.CreateVersion7(), CustomerId = customer, Directory = directory, Name = "Microsoft 365", CreatedUtc = now, CreatedBy = by };
        (t.App, t.Service, t.Secret, t.SecretUntil, t.Exchange, t.ConnectedUtc, t.ConnectedAs, t.Error, t.ErrorSinceUtc) = (app, service, client.Seal(secret), until, exchange, now, account.Length > 255 ? account[..255] : account, null, null);
        if (known is null)
        {
            db.M365Tenants.Add(t);
            foreach (var id in M365Sensor.Standard) if (Preset(id, t.Id, by, now) is { } check) db.Checks.Add(check);
        }
        await db.SaveChangesAsync(CancellationToken.None);
        client.Forget(t.Id);
        checks.Touch();
        ReadSoon(t.Id);
        return t;
    }

    internal CheckEntity? Preset(string sensor, Guid tenant, string by, DateTimeOffset now)
    {
        if (checks.Sensors.Find(sensor) is not { } m) return null;
        CheckEntity check = new() { Id = Guid.CreateVersion7(), M365TenantId = tenant, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by };
        return checks.Fill(check, new(null, m.Id, m.Name, m.IntervalSeconds, m.Fields.Where(f => f.Default is not null).ToDictionary(f => f.Key, f => f.Default!), m.Limits.Where(l => l.Default is not null).ToDictionary(l => l.Key, l => l.Default!.Value), m.Confirm)) is null ? check : null;
    }

    public async Task RemoveAsync(BastionDbContext db, M365TenantEntity t, CancellationToken ct)
    {
        // Die Stände der Checks haben keinen Fremdschlüssel auf das Gerät, gehen aber mit dem Check.
        await db.M365Tenants.Where(x => x.Id == t.Id).ExecuteDeleteAsync(ct);
        client.Forget(t.Id);
        checks.Touch();
    }

    // ---- Lesen ----

    /// <param name="area">Nur dieser Bereich, null = alles.</param>
    public void ReadSoon(Guid tenant, string? area = null) { if (!demo.Enabled && _waiting.TryAdd(tenant, 0)) _due.Writer.TryWrite((tenant, area)); }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (demo.Enabled) return;
        await Task.WhenAll(ClockAsync(stoppingToken), System.Threading.Tasks.Parallel.ForEachAsync(_due.Reader.ReadAllAsync(stoppingToken), new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = stoppingToken }, async (due, ct) =>
        {
            try { await ReadAsync(due.Id, due.Area is { } one ? [one] : null, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Microsoft 365 {Tenant} nicht gelesen", due.Id); }
        }));
    }

    private async Task ClockAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(ct))
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var now = time.GetUtcNow();
                var tenants = await db.M365Tenants.AsNoTracking().Select(t => new { t.Id, t.IntervalHours, t.ReadUtc, t.ConnectedUtc }).ToListAsync(ct);
                if (tenants.Count == 0) continue;
                var areas = (await db.M365Areas.AsNoTracking().Select(a => new { a.TenantId, a.Kind, a.TriedUtc, Bad = a.Problem != null }).ToListAsync(ct)).ToLookup(a => a.TenantId);
                foreach (var t in tenants)
                {
                    // Das erste Lesen kann länger dauern als eine Minute.
                    if (_running.ContainsKey(t.Id)) continue;
                    var bad = _lacking.ContainsKey(t.Id) || areas[t.Id].Any(a => a.Bad);
                    if (t.ReadUtc is not { } read || now - read >= TimeSpan.FromHours(t.IntervalHours) || bad && now - t.ConnectedUtc < Settling && now - read >= Again) ReadSoon(t.Id);
                    else if (areas[t.Id].FirstOrDefault(a => a.Kind == M365Areas.Health) is { } health && now - health.TriedUtc >= HealthEvery) ReadSoon(t.Id, M365Areas.Health);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Fällige Microsoft 365 nicht gefunden"); }
    }

    /// <param name="only">Nur diese Bereiche, null = alle.</param>
    internal async Task ReadAsync(Guid id, IReadOnlyCollection<string>? only, CancellationToken ct)
    {
        _running[id] = "";
        _waiting.TryRemove(id, out _);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (await db.M365Tenants.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } t) return;
            string? error = null;
            M365Reader.Known known = new();
            try
            {
                if (only is null)
                {
                    // Mit einem neuen Token, das alte kennt inzwischen vergebene Rechte nicht.
                    client.Forget(t.Id);
                    _lacking.TryRemove(t.Id, out _);
                    if (time.GetUtcNow() - t.ConnectedUtc < TimeSpan.FromMinutes(3)) await client.SettleAsync(t, [.. M365Reader.Permissions(false).Select(p => p.Name)], ct);
                    var (name, domain) = await reader.OrganizationAsync(t, ct);
                    if (t.Name == "Microsoft 365" && name.Length > 0) t.Name = name.Length > 100 ? name[..100] : name;
                    (t.Organization, t.Domain) = (Cut(name), Cut(domain));
                }
            }
            catch (M365Exception e) { if (e.SignIn) error = e.Message; }
            if (error is null)
                foreach (var (area, _) in M365Areas.All.Where(a => only is null || only.Contains(a.Key)))
                {
                    _running[id] = area;
                    if (!await AreaAsync(db, t, area, known, ct)) { error = t.Error; break; }
                }
            var now = time.GetUtcNow();
            if (error is not null) t.ErrorSinceUtc ??= now;
            else (t.Error, t.ErrorSinceUtc) = (null, null);
            t.Error = error;
            if (only is null) t.ReadUtc = now;
            await db.SaveChangesAsync(ct);
            await MeasureAsync(db, id, ct);
        }
        catch (DbUpdateConcurrencyException) { /* Inzwischen getrennt. */ }
        finally { _running.TryRemove(id, out _); }
        static string Cut(string text) => text.Length > 255 ? text[..255] : text;
    }

    /// <returns>false = schon die Anmeldung geht nicht, dann hat der Rest keinen Zweck.</returns>
    private async Task<bool> AreaAsync(BastionDbContext db, M365TenantEntity t, string area, M365Reader.Known known, CancellationToken ct)
    {
        string? json = null, problem = null;
        try
        {
            var data = await reader.ReadAsync(t, area, known, ct);
            if (data.Closed.ContainsValue("right")) _lacking[t.Id] = 0;
            json = JsonSerializer.Serialize<object>(data, M365Areas.Json);
        }
        catch (M365Exception e)
        {
            if (e.SignIn) { t.Error = e.Message; return false; }
            problem = e.Message;
            logger.LogInformation("Microsoft 365 {Tenant}, {Area}: {Status} {Code}", t.Id, area, (int)e.Status, e.Code);
        }
        // Eine unerwartete Antwort in einem Bereich soll die anderen nicht mitreißen.
        catch (Exception e) when (e is not OperationCanceledException)
        {
            problem = "Microsoft hat etwas geantwortet, das Bastion nicht lesen kann.";
            logger.LogWarning(e, "Microsoft 365 {Tenant}, {Area}", t.Id, area);
        }
        if (await db.M365Areas.FirstOrDefaultAsync(a => a.TenantId == t.Id && a.Kind == area, ct) is not { } row) db.M365Areas.Add(row = new() { TenantId = t.Id, Kind = area });
        row.TriedUtc = time.GetUtcNow();
        row.Problem = problem;
        if (json is not null) (row.DataJson, row.AtUtc) = (CleanText.Any(json) ?? "{}", row.TriedUtc);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task MeasureAsync(BastionDbContext db, Guid id, CancellationToken ct)
    {
        var due = (await checks.ForTenantsAsync(db, db.M365Tenants.Where(t => t.Id == id), ct)).GetValueOrDefault(id)?.Where(c => c.Runs).Select(c => c.Check).ToList();
        if (due is { Count: > 0 }) await server.RunAsync(id, false, due, false, ct);
    }
}
