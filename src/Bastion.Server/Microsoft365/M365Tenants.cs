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
    public const string AppName = "Bastion RMM (nur lesen)", ManageName = "Bastion RMM";
    private const string ReadsText = "Von Bastion RMM angelegt. Liest Benutzer, Lizenzen, Postfachgrößen, Geräte und Sicherheit, ändert nichts und liest keine E-Mails oder Dateien.",
        ManagesText = "Von Bastion RMM angelegt. Liest und verwaltet Benutzer, Lizenzen, Gruppen, Postfächer und Geräte. Liest keine E-Mails oder Dateien.";
    public const int MaxPerCustomer = 20;
    public static readonly IReadOnlyList<int> Intervals = [1, 3, 6, 12, 24];
    private const int Parallel = 3;
    /// <summary>Störungen ändern sich schneller als alles andere und kosten fast nichts.</summary>
    private static readonly IReadOnlyList<(string Area, TimeSpan Every)> Quick = [(M365Areas.Guard, TimeSpan.FromMinutes(5)), (M365Areas.Alerts, TimeSpan.FromMinutes(10)), (M365Areas.Health, TimeSpan.FromMinutes(30)), (M365Areas.Rules, TimeSpan.FromHours(1))];
    /// <summary>Diese Checks legt Bastion an, sobald es den Bereich zum ersten Mal lesen kann.</summary>
    private static readonly IReadOnlyDictionary<string, (string Sensor, string Right)> Arrives = new Dictionary<string, (string, string)>
        { [M365Areas.Alerts] = (M365AlertSensor.Key, M365Reader.AlertRight), [M365Areas.Rules] = (M365RuleSensor.Key, M365Reader.RuleRight), [M365Areas.Guard] = (M365EmergencySensor.Key, "") };
    /// <summary>So lange braucht Microsoft meist, bis eine Änderung überall steht. Früher gelesen käme noch der alte Stand.</summary>
    private static readonly TimeSpan Echo = TimeSpan.FromMinutes(2);
    /// <summary>Neue Rechte gelten bei Microsoft nicht sofort. In der ersten Stunde nach dem Verbinden versucht es Bastion deshalb öfter.</summary>
    internal static readonly TimeSpan Settling = TimeSpan.FromHours(1);
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(5);

    private readonly Channel<(Guid Id, string? Area)> _due = Channel.CreateUnbounded<(Guid, string?)>();
    private readonly ConcurrentDictionary<Guid, string> _running = new();
    private readonly ConcurrentDictionary<(Guid Id, string? Area), byte> _waiting = new();
    private readonly ConcurrentDictionary<(Guid Id, string Area), DateTimeOffset> _later = new();
    /// <summary>Hier fehlten beim letzten Lesen noch Rechte.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _lacking = new();
    private sealed record Pending(Guid Customer, Guid? Tenant, bool Exchange, bool Manage, bool Names, bool Keys);
    private readonly ConcurrentDictionary<Guid, Pending> _open = new();
    private static string Key(Guid user) => $"m365:{user:N}";

    /// <summary>Was gerade gelesen wird. Leer = wartet noch, null = nichts.</summary>
    public string? Reading(Guid tenant) => _running.TryGetValue(tenant, out var area) ? area : _waiting.ContainsKey((tenant, null)) ? "" : null;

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
    /// <param name="manage">Auch die Rechte zum Ändern. Schließt Exchange ein.</param>
    /// <param name="keys">Auch BitLocker-Schlüssel aus Entra holen dürfen.</param>
    /// <param name="names">In den Berichten Namen statt Platzhalter zeigen, das stellt der Administrator dabei um.</param>
    public async Task<(string Code, string Address, DateTimeOffset Until)> StartAsync(Guid user, Guid customer, Guid? tenant, bool exchange, bool manage, bool names, bool keys, CancellationToken ct)
    {
        _open[user] = new(customer, tenant, exchange || manage, manage, names, keys);
        // Beim Erneuern auch ohne neue Rolle, dann kann Bastion eine alte wieder wegnehmen.
        return await setup.StartAsync(Key(user), role: exchange || manage || tenant is not null, ct, names);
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
        IReadOnlyList<string> roles = wish.Manage ? [M365Reader.UserAdmin, M365Reader.ExchangeAdmin] : wish.Exchange ? [M365Reader.GlobalReader] : [];
        IReadOnlyList<string> retire = [.. wish.Manage ? [] : M365Reader.Changing.Select(p => p.Name), .. wish.Exchange ? Array.Empty<string>() : [M365Reader.ExchangeRight], .. wish.Keys ? Array.Empty<string>() : [M365Reader.KeyRight], .. new[] { M365Reader.GlobalReader, M365Reader.UserAdmin, M365Reader.ExchangeAdmin }.Except(roles)];
        var ready = await setup.SetUpAsync(admin, new(wish.Manage ? ManageName : AppName, wish.Manage ? ManagesText : ReadsText, M365Reader.Permissions(wish.Exchange, wish.Manage, wish.Keys),
            known?.Service.Length > 0 ? known.App : null, roles, wish.Names, retire, [MicrosoftSetup.Trace]), async app =>
                saved = await SaveAsync(db, wish.Customer, known, directory, app.App, app.Service, Notifier.CertificateMark + app.Pfx, DateOnly.FromDateTime(app.Until.UtcDateTime), wish.Exchange, wish.Manage, wish.Keys, admin.Account, by));
        var missing = ready.Missing;
        var note = missing.Contains(M365Reader.UserAdmin) ? "Microsoft hat die Rolle „Benutzeradministrator“ nicht vergeben. Kennwörter kann Bastion hier deshalb nicht setzen."
            : missing.Any(m => m is M365Reader.ExchangeRight or M365Reader.ExchangeAdmin) && wish.Manage ? "Microsoft hat das Recht für Exchange nicht vergeben. Postfächer kann Bastion hier deshalb nicht ändern. Alles andere geht."
            : missing.Any(m => m is M365Reader.ExchangeRight or M365Reader.GlobalReader) ? "Die Weiterleitungen am Postfach kann Bastion nicht lesen, weil Microsoft das Recht dafür nicht vergeben hat. Alles andere geht."
            : missing.Contains(M365Reader.KeyRight) ? "Microsoft hat das Recht für die BitLocker-Schlüssel nicht vergeben. Alles andere geht."
            : missing.Contains(MicrosoftSetup.NamesMissing) ? "Die Namen in den Berichten ließen sich nicht einschalten. Alles andere geht." : null;
        return new(saved!, known is null, admin.Account, note);
    }

    /// <summary>Weg von Hand, wenn der Kunde die Anmeldung mit Code sperrt: Verzeichnis, Anwendung und Geheimnis eintragen. Bastion prüft die Anmeldung, bevor es speichert.</summary>
    public async Task<Connected> ByHandAsync(BastionDbContext db, Guid customer, Guid? tenant, string? directory, string? app, string? secret, DateOnly? until, bool exchange, bool manage, bool keys, string by, CancellationToken ct)
    {
        if (!Guid.TryParse(directory?.Trim(), out var place) || !Guid.TryParse(app?.Trim(), out var id)) throw new MicrosoftSetupException("Verzeichnis-ID und Anwendungs-ID sehen so aus: 00000000-0000-0000-0000-000000000000. Beide stehen in Entra auf der Übersicht der Anwendung.");
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 500) throw new MicrosoftSetupException("Trage den Wert des Geheimnisses ein, nicht seine ID.");
        var known = await PlaceAsync(db, customer, tenant, place.ToString(), ct);
        M365TenantEntity probe = new() { Id = Guid.NewGuid(), Directory = place.ToString(), App = id.ToString(), Secret = client.Seal(secret.Trim()) };
        try { await client.TokenAsync(probe, false, ct); }
        catch (M365Exception e) { throw new MicrosoftSetupException(e.Message); }
        finally { client.Forget(probe.Id); }
        return new(await SaveAsync(db, customer, known, place.ToString(), id.ToString(), "", secret.Trim(), until, exchange || manage, manage, keys, "", by), known is null, "", null);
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

    private async Task<M365TenantEntity> SaveAsync(BastionDbContext db, Guid customer, M365TenantEntity? known, string directory, string app, string service, string secret, DateOnly? until, bool exchange, bool manage, bool keys, string account, string by)
    {
        var now = time.GetUtcNow();
        var t = known ?? new() { Id = Guid.CreateVersion7(), CustomerId = customer, Directory = directory, Name = "Microsoft 365", CreatedUtc = now, CreatedBy = by };
        (t.App, t.Service, t.Secret, t.SecretUntil, t.Exchange, t.Manage, t.Granted, t.Keys, t.ConnectedUtc, t.ConnectedAs, t.Error, t.ErrorSinceUtc) = (app, service, client.Seal(secret), until, exchange, manage, manage, keys, now, account.Length > 255 ? account[..255] : account, null, null);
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
    public void ReadSoon(Guid tenant, string? area = null) { if (!demo.Enabled && !_waiting.ContainsKey((tenant, null)) && _waiting.TryAdd((tenant, area), 0)) _due.Writer.TryWrite((tenant, area)); }
    /// <summary>Nach einer Änderung. Bis Microsoft sie überall kennt, zeigt Bastion, was es selbst weiß.</summary>
    public void ReadLater(Guid tenant, params IEnumerable<string> areas) { foreach (var area in areas) _later[(tenant, area)] = time.GetUtcNow() + Echo; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (demo.Enabled) return;
        await Task.WhenAll(ClockAsync(stoppingToken), System.Threading.Tasks.Parallel.ForEachAsync(_due.Reader.ReadAllAsync(stoppingToken), new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = stoppingToken }, async (due, ct) =>
        {
            try { await ReadAsync(due.Id, due.Area, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Microsoft 365 {Tenant} nicht gelesen", due.Id); }
        }));
    }

    /// <summary>Misst die Checks neu, ohne Microsoft zu fragen, etwa nachdem jemand den Sollzustand geändert hat.</summary>
    public void MeasureSoon(Guid tenant) { if (!demo.Enabled) _due.Writer.TryWrite((tenant, Measure)); }
    private const string Measure = "measure";

    private async Task ClockAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(ct))
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var now = time.GetUtcNow();
                foreach (var (key, at) in _later) if (at <= now && !_running.ContainsKey(key.Id) && _later.TryRemove(key, out _)) ReadSoon(key.Id, key.Area);
                var tenants = await db.M365Tenants.AsNoTracking().Select(t => new { t.Id, t.IntervalHours, t.ReadUtc, t.ConnectedUtc, Guarded = t.EmergencyJson != "[]" }).ToListAsync(ct);
                if (tenants.Count == 0) continue;
                var areas = (await db.M365Areas.AsNoTracking().Select(a => new { a.TenantId, a.Kind, a.TriedUtc, Bad = a.Problem != null }).ToListAsync(ct)).ToLookup(a => a.TenantId);
                foreach (var t in tenants)
                {
                    // Das erste Lesen kann länger dauern als eine Minute.
                    if (_running.ContainsKey(t.Id)) continue;
                    var bad = _lacking.ContainsKey(t.Id) || areas[t.Id].Any(a => a.Bad);
                    if (t.ReadUtc is not { } read || now - read >= TimeSpan.FromHours(t.IntervalHours) || bad && now - t.ConnectedUtc < Settling && now - read >= Again) ReadSoon(t.Id);
                    else foreach (var (area, every) in Quick) if ((area != M365Areas.Guard || t.Guarded) && areas[t.Id].FirstOrDefault(a => a.Kind == area) is { } row && now - row.TriedUtc >= every) ReadSoon(t.Id, area);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Fällige Microsoft 365 nicht gefunden"); }
    }

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <param name="only">Nur dieser Bereich, null = alle.</param>
    internal async Task ReadAsync(Guid id, string? only, CancellationToken ct)
    {
        // Zwei Durchgänge zugleich würden sich die Stände gegenseitig überschreiben.
        var gate = _gates.GetOrAdd(id, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (only == Measure) { await MeasureAsync(db, id, ct); return; }
            _running[id] = "";
            _waiting.TryRemove((id, only), out _);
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
                    if (time.GetUtcNow() - t.ConnectedUtc < TimeSpan.FromMinutes(3)) await client.SettleAsync(t, [.. M365Reader.Permissions(false, t.Manage, t.Keys).Where(p => p.Resource == MicrosoftSetup.Graph).Select(p => p.Name)], ct);
                    var (name, domain) = await reader.OrganizationAsync(t, ct);
                    if (t.Name == "Microsoft 365" && name.Length > 0) t.Name = name.Length > 100 ? name[..100] : name;
                    (t.Organization, t.Domain) = (Cut(name), Cut(domain));
                }
            }
            catch (M365Exception e) { if (e.SignIn) error = e.Message; }
            if (error is null)
                foreach (var (area, _) in M365Areas.All.Concat(M365Areas.Quiet).Where(a => only is null ? a.Key != M365Areas.Guard || t.EmergencyJson != "[]" : only == a.Key))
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
        finally { _running.TryRemove(id, out _); gate.Release(); }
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
        // Den Check auf Meldungen von Defender gibt es zum Beispiel erst, wenn Microsoft sie auch herausgibt. Ohne Defender hieße er nur „nicht verfügbar“.
        if (json is not null && Arrives.TryGetValue(area, out var first) && !M365Areas.Read<M365Plain>(json).Closed.ContainsKey(first.Right) && (row.AtUtc is null || M365Areas.Read<M365Plain>(row.DataJson).Closed.ContainsKey(first.Right))
            && !await db.Checks.AnyAsync(c => c.M365TenantId == t.Id && c.Sensor == first.Sensor, ct) && Preset(first.Sensor, t.Id, t.CreatedBy, row.TriedUtc) is { } check) { db.Checks.Add(check); checks.Touch(); }
        if (json is not null) (row.DataJson, row.AtUtc) = (CleanText.Any(json) ?? "{}", row.TriedUtc);
        if (json is not null) row.SummaryJson = M365Summary.Of(area, row.DataJson, row.TriedUtc);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task MeasureAsync(BastionDbContext db, Guid id, CancellationToken ct)
    {
        var due = (await checks.ForTenantsAsync(db, db.M365Tenants.Where(t => t.Id == id), ct)).GetValueOrDefault(id)?.Where(c => c.Runs).Select(c => c.Check).ToList();
        if (due is { Count: > 0 }) await server.RunAsync(id, false, due, false, ct);
    }
}
