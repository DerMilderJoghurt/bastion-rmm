using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Geo;
using Bastion.Server.Remote;
using Bastion.Server.RustDesk;
using Bastion.Server.Updates;
using Bastion.Server.Upkeep.Updater;
using Bastion.Server.Vulnerabilities;
using Bastion.Extensions;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Upkeep;

/// <param name="State">ok, update, error, off, loading (läuft im Hintergrund weiter) oder waiting (noch nie geladen).</param>
/// <param name="Latest">Neueste Version, leer = unbekannt.</param>
/// <param name="Link">Seite, auf der es weitergeht.</param>
public sealed record UpdateRow(string Key, [property: AsIs] string Name, string Text, [property: AsIs] string Installed, [property: AsIs] string Latest, string State, string Note = "", string Link = "");

/// <param name="Bastion">Neueste veröffentlichte Version von Bastion, wenn sie neuer ist als die laufende.</param>
public sealed record UpdateReport(DateTimeOffset CheckedUtc, string? Bastion, IReadOnlyList<UpdateRow> Rows);

/// <summary>Sucht nach Updates für alles, was zu Bastion selbst gehört (ab 0.75.0). Nur auf Knopfdruck, das letzte Ergebnis bleibt gespeichert.</summary>
public sealed class UpdateChecks(IHttpClientFactory http, IServiceScopeFactory scopes, IOptions<BastionOptions> options, AgentSource agents, ConnectSetup connect, ExtensionCatalog catalog, ExtensionSource extensions,
    RustDeskUpdates rustDeskUpdates, RustDeskVersions rustDesk, VulnFeeds vulnerabilities, GeoData geo, TimeProvider time)
{
    private const string Key = "upkeep.updates", PostgresVersions = "https://www.postgresql.org/versions.json";
    public const string Releases = "https://github.com/" + AgentSource.DefaultRepository + "/releases";
    private const string ExtensionKey = "extension:", AgentWaits = "Die neue Version liegt bereit und muss noch freigegeben werden.";
    private static readonly Comparer<string> Order = Comparer<string>.Create(UpdateSignature.CompareVersions);
    private readonly SemaphoreSlim _busy = new(1, 1);
    public bool Busy => _busy.CurrentCount == 0;

    /// <summary>Neuere Version von Bastion aus der letzten Suche, null ohne eine.</summary>
    public async Task<string?> NewerAsync(BastionDbContext db, CancellationToken ct)
    {
        try { return await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json ? Newer(JsonSerializer.Deserialize<UpdateReport>(json)?.Bastion) : null; }
        catch (JsonException) { return null; }
    }

    private static string? Newer(string? found) => found is not null && UpdateSignature.CompareVersions(found, AppInfo.Version) > 0 ? found : null;

    /// <summary>
    /// Das Ergebnis der letzten Suche, verglichen mit dem, was jetzt läuft: Installierte Versionen und der Stand der Datenquellen kommen immer frisch (ab 0.96.0).
    /// Bis dahin blieb beides so stehen, wie es bei der Suche war.
    /// </summary>
    public async Task<UpdateReport?> LastAsync(BastionDbContext db, CancellationToken ct)
    {
        UpdateReport? report;
        try { report = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json ? JsonSerializer.Deserialize<UpdateReport>(json) : null; }
        catch (JsonException) { return null; }
        if (report is null) return null;
        var releases = await ReleasesAsync(db, ct);
        var (agent, newest) = (Released(releases), releases.Select(r => r.Version).OrderDescending(Order).FirstOrDefault() ?? "");
        var postgres = await PostgresVersionAsync(db, ct);
        var rows = new List<UpdateRow>();
        foreach (var row in report.Rows)
        {
            if (row.Key.StartsWith(ExtensionKey, StringComparison.Ordinal))
            {
                // Entfernte Erweiterungen fallen weg.
                if (catalog.All.FirstOrDefault(e => ExtensionKey + e.State.Id == row.Key) is { } e) rows.Add(Now(row, e.State.Version));
                continue;
            }
            rows.Add(row.Key switch
            {
                "bastion" => Now(row, AppInfo.Version),
                "agent" => row.State is "off" or "error" ? row with { Installed = agent } : Now(row with { Latest = newest }, agent, AgentWaits),
                "connect" => row with { Installed = connect.Version ?? "", Latest = connect.Version ?? "", State = connect.Version is null ? "off" : "ok" },
                "postgresql" => Now(row, postgres),
                "rustdesk" => row with { Installed = rustDesk.Current.Version, State = row.State is not ("ok" or "update") ? row.State : RustDeskVersions.IsNewer(row.Latest, rustDesk.Current.Version) ? "update" : "ok" },
                "vulnerabilities" => await VulnerabilitiesAsync(db, ct),
                "geo" => Geo(),
                _ => row,
            });
        }
        return report with { Bastion = Newer(report.Bastion), Rows = rows };
    }

    /// <summary>Vergleicht die zuletzt gefundene Version mit der, die jetzt läuft.</summary>
    /// <param name="note">Hinweis, wenn erst durch den Vergleich ein Update daraus wird.</param>
    internal static UpdateRow Now(UpdateRow row, string installed, string note = "")
    {
        if (row.State is not ("ok" or "update") || row.Latest.Length == 0 || installed.Length == 0) return row with { Installed = installed };
        if (UpdateSignature.CompareVersions(row.Latest, installed) > 0) return row with { Installed = installed, State = "update", Note = row.State == "update" && row.Note.Length > 0 ? row.Note : note };
        // Seit der Suche aktualisiert, vielleicht sogar auf eine Version, die es damals noch nicht gab.
        return row with { Installed = installed, Latest = installed, State = "ok", Note = row.State == "ok" ? row.Note : "" };
    }

    /// <returns>null, wenn schon eine Suche läuft.</returns>
    public async Task<UpdateReport?> CheckAsync(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) return null;
        try
        {
            string? bastion = null;
            var rows = await Task.WhenAll(
                One("bastion", "Bastion", "Server und Weboberfläche", AppInfo.Version, async () =>
                {
                    var newest = await NewestAsync(ct);
                    if (UpdateSignature.CompareVersions(newest, AppInfo.Version) > 0) bastion = newest;
                    return (newest, bastion is null ? "ok" : "update", "", Releases);
                }),
                AgentAsync(ct),
                One("connect", "Bastion Connect", "Programm für SSH, RDP und VPN", connect.Version ?? "", () => Task.FromResult((connect.Version ?? "", connect.Version is null ? "off" : "ok", "Kommt mit jeder Version von Bastion.", ""))),
                PostgresAsync(ct),
                One("rustdesk", "RustDesk", "Zweite Fernwartung", rustDesk.Current.Version, async () =>
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await rustDeskUpdates.CheckAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
                    if (rustDeskUpdates.LastError is { } error) throw new InvalidDataException(error);
                    var found = rustDesk.State.Found?.Version ?? "";
                    return (found, RustDeskVersions.IsNewer(found, rustDesk.Current.Version) ? "update" : "ok", "", "/settings/rustdesk");
                }),
                RefreshAsync(ct), Task.FromResult(Geo(refresh: true)));
            var all = rows.ToList();
            all.InsertRange(4, await ExtensionsAsync(ct));
            var report = new UpdateReport(time.GetUtcNow(), bastion, all);
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
                if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
                row.Value = JsonSerializer.Serialize(report);
                await db.SaveChangesAsync(ct);
            }
            return report;
        }
        finally { _busy.Release(); }
    }

    private static async Task<UpdateRow> One(string key, string name, string text, string installed, Func<Task<(string Latest, string State, string Note, string Link)>> check)
    {
        try { var (latest, state, note, link) = await check(); return new(key, name, text, installed, latest, state, note, link); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidDataException or AgentPackageException or ExtensionException or OperationCanceledException or Npgsql.NpgsqlException)
        {
            return new(key, name, text, installed, "", "error", ex is OperationCanceledException ? "Keine Antwort innerhalb von 30 Sekunden." : ex.Message);
        }
    }

    /// <summary>Höchste veröffentlichte Version von Bastion. Im selben Repository liegen auch die Agents, deren Releases anders heißen.</summary>
    private async Task<string> NewestAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var client = http.CreateClient(AgentSource.HttpClientName);
        var list = await client.GetFromJsonAsync<List<AgentSource.GitHubRelease>>($"{options.Value.AgentSourceApi.TrimEnd('/')}/repos/{AgentSource.DefaultRepository}/releases?per_page=100", limit.Token) ?? [];
        return Newest(list) ?? throw new InvalidDataException("GitHub zeigt keine veröffentlichte Version.");
    }

    internal static string? Newest(IEnumerable<AgentSource.GitHubRelease> releases)
        => releases.Where(r => !r.Draft && !r.Prerelease && r.TagName.StartsWith('v') && UpdaterFiles.IsVersion(r.TagName[1..])).Select(r => r.TagName[1..]).OrderDescending(Order).FirstOrDefault();

    private static Task<List<AgentReleaseEntity>> ReleasesAsync(BastionDbContext db, CancellationToken ct) => db.AgentReleases.AsNoTracking().Where(r => r.Kind == AgentReleaseEntity.AgentKind).ToListAsync(ct);
    private static string Released(IEnumerable<AgentReleaseEntity> releases) => releases.Where(r => r.ReleasedUtc is not null).Select(r => r.Version).OrderDescending(Order).FirstOrDefault() ?? AppInfo.AgentVersion;

    private async Task<UpdateRow> AgentAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var installed = Released(await ReleasesAsync(db, ct));
        return await One("agent", "Agent", "Freigegebene Version für die Geräte", installed, async () =>
        {
            if (!agents.Settings.Enabled) return ("", "off", "Die Suche nach Agents ist ausgeschaltet.", "/settings/agent-version");
            await agents.CheckAsync(ct);
            var latest = (await ReleasesAsync(db, ct)).Select(r => r.Version).OrderDescending(Order).FirstOrDefault() ?? installed;
            return UpdateSignature.CompareVersions(latest, installed) > 0 ? (latest, "update", AgentWaits, "/settings/agent-version") : (latest, "ok", "", "/settings/agent-version");
        });
    }

    internal static async Task<string> PostgresVersionAsync(BastionDbContext db, CancellationToken ct)
        => (await db.Database.SqlQuery<string>($"select current_setting('server_version') as \"Value\"").FirstAsync(ct)).Split(' ')[0];

    private async Task<UpdateRow> PostgresAsync(CancellationToken ct)
    {
        string installed;
        await using (var scope = scopes.CreateAsyncScope())
            installed = await PostgresVersionAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
        return await One("postgresql", "PostgreSQL", "Datenbank, eigener Container", installed, async () =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            using var client = http.CreateClient(AgentSource.HttpClientName);
            var (latest, ends) = Postgres(JsonNode.Parse(await client.GetStringAsync(PostgresVersions, limit.Token)), installed) ?? throw new InvalidDataException($"PostgreSQL {installed} steht nicht in der Liste von postgresql.org.");
            var newer = Version.TryParse(latest, out var a) && Version.TryParse(installed, out var b) && a > b;
            return (latest, newer ? "update" : "ok", newer ? "Bastion aktualisiert die Datenbank nicht selbst. Lade das Image neu: docker compose pull db && docker compose up -d db"
                : ends is { } end ? $"PostgreSQL {installed.Split('.')[0]} bekommt Updates bis {end:MM.yyyy}." : "", "");
        });
    }

    /// <summary>Neueste Ausgabe derselben Hauptversion. Eine neue Hauptversion braucht einen Umzug der Daten und wird deshalb nicht angeboten.</summary>
    internal static (string Latest, DateOnly? Ends)? Postgres(JsonNode? json, string installed)
    {
        var major = installed.Split('.')[0];
        var row = (json as JsonArray)?.FirstOrDefault(v => v?["major"]?.ToString() == major);
        return row?["latestMinor"]?.ToString() is { Length: > 0 } minor ? ($"{major}.{minor}", DateOnly.TryParse(row["eolDate"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var end) ? end : null) : null;
    }

    private async Task<List<UpdateRow>> ExtensionsAsync(CancellationToken ct)
    {
        var rows = new List<UpdateRow>();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var errors = new List<string>();
        foreach (var source in extensions.All) try { await extensions.CheckAsync(db, source.Id, ct); } catch (ExtensionException ex) { errors.Add(ex.Message); }
        foreach (var e in catalog.All)
        {
            var newer = extensions.Newer(e.State.Id) is { } v && UpdateSignature.CompareVersions(v, e.State.Version) > 0 ? v : null;
            rows.Add(new(ExtensionKey + e.State.Id, e.State.Name, "Erweiterung", e.State.Version, newer ?? e.State.Version, newer is null ? "ok" : "update", "", "/settings/extensions"));
        }
        if (errors.Count > 0) rows.Add(new("extensions", "GitHub", "Hinterlegte Repositorys der Erweiterungen", "", "", "error", string.Join(" ", errors.Take(3)), "/settings/extensions"));
        return rows;
    }

    private async Task<UpdateRow> RefreshAsync(CancellationToken ct)
    {
        if (vulnerabilities.Enabled) vulnerabilities.Refresh();
        await using var scope = scopes.CreateAsyncScope();
        return await VulnerabilitiesAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
    }

    private async Task<UpdateRow> VulnerabilitiesAsync(BastionDbContext db, CancellationToken ct)
    {
        var row = new UpdateRow("vulnerabilities", "CVE", "Schwachstellen-Daten", "", "", "off", "Das Laden der Schwachstellen-Daten ist ausgeschaltet.", "/settings/vulnerabilities");
        if (!vulnerabilities.Enabled) return row;
        var feeds = await db.VulnFeeds.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct);
        var loaded = feeds.Max(f => f.FetchedUtc) is { } at ? $"{TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local):dd.MM.yyyy, HH:mm}" : "";
        return Data(row, loaded, vulnerabilities.Busy, [.. feeds.Where(f => f.Error is not null).Select(f => $"{VulnFeeds.Label(f.Key)}: {f.Error}")]);
    }

    private UpdateRow Geo(bool refresh = false)
    {
        if (refresh) geo.Refresh();
        var sources = geo.Sources.Where(s => s.On).ToList();
        return Data(new("geo", "DB-IP, GeoNames", "Standortdaten für die Weltkarte", "", "", "", "", "/settings/map"), sources.Max(s => s.Month) is { } m ? $"{m:MM.yyyy}" : "", geo.Busy, [.. sources.Where(s => s.Error is not null).Select(s => $"{s.From}: {s.Error}")]);
    }

    /// <summary>Stand einer Datenquelle: lädt gerade, Fehler oder geladen.</summary>
    /// <param name="loaded">Stand der Daten, leer = noch nie geladen.</param>
    internal static UpdateRow Data(UpdateRow row, string loaded, bool busy, IReadOnlyList<string> errors) => busy ? row with { Installed = loaded, State = "loading", Note = "Neue Daten lädt Bastion gerade im Hintergrund." }
        : errors.Count > 0 ? row with { Installed = loaded, State = "error", Note = string.Join(" ", errors.Take(2)) + (errors.Count > 2 ? $" Dazu {errors.Count - 2} weitere." : "") }
        : loaded.Length == 0 ? row with { State = "waiting", Note = "" } : row with { Installed = loaded, Latest = loaded, State = "ok", Note = "" };
}
