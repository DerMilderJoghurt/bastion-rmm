using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Geo;
using Bastion.Server.Languages;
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

/// <param name="State">ok, update, error, off oder loading (läuft im Hintergrund weiter).</param>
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
    private readonly SemaphoreSlim _busy = new(1, 1);
    public bool Busy => _busy.CurrentCount == 0;

    public async Task<UpdateReport?> LastAsync(BastionDbContext db, CancellationToken ct)
    {
        try
        {
            var report = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json ? JsonSerializer.Deserialize<UpdateReport>(json) : null;
            // Seitdem installiert.
            return report is { Bastion: { } b } && UpdateSignature.CompareVersions(b, AppInfo.Version) <= 0 ? null : report;
        }
        catch (JsonException) { return null; }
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
                Task.FromResult(Vulnerabilities()), Task.FromResult(Geo()));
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
        => releases.Where(r => !r.Draft && !r.Prerelease && r.TagName.StartsWith('v') && UpdaterFiles.IsVersion(r.TagName[1..])).Select(r => r.TagName[1..]).OrderDescending(Comparer<string>.Create(UpdateSignature.CompareVersions)).FirstOrDefault();

    private async Task<UpdateRow> AgentAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var order = Comparer<string>.Create(UpdateSignature.CompareVersions);
        async Task<List<AgentReleaseEntity>> AllAsync() => await db.AgentReleases.AsNoTracking().Where(r => r.Kind == AgentReleaseEntity.AgentKind).ToListAsync(ct);
        var installed = (await AllAsync()).Where(r => r.ReleasedUtc is not null).Select(r => r.Version).OrderDescending(order).FirstOrDefault() ?? AppInfo.AgentVersion;
        return await One("agent", "Agent", "Freigegebene Version für die Geräte", installed, async () =>
        {
            if (!agents.Settings.Enabled) return ("", "off", "Die Suche nach Agents ist ausgeschaltet.", "/settings/agent-version");
            await agents.CheckAsync(ct);
            var latest = (await AllAsync()).Select(r => r.Version).OrderDescending(order).FirstOrDefault() ?? installed;
            return UpdateSignature.CompareVersions(latest, installed) > 0 ? (latest, "update", "Die neue Version liegt bereit und muss noch freigegeben werden.", "/settings/agent-version") : (latest, "ok", "", "/settings/agent-version");
        });
    }

    private async Task<UpdateRow> PostgresAsync(CancellationToken ct)
    {
        string installed;
        await using (var scope = scopes.CreateAsyncScope())
            installed = (await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Database.SqlQuery<string>($"select current_setting('server_version') as \"Value\"").FirstAsync(ct)).Split(' ')[0];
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
            rows.Add(new("extension:" + e.State.Id, e.State.Name, "Erweiterung", e.State.Version, newer ?? e.State.Version, newer is null ? "ok" : "update", "", "/settings/extensions"));
        }
        if (errors.Count > 0) rows.Add(new("extensions", "GitHub", "Hinterlegte Repositorys der Erweiterungen", "", "", "error", string.Join(" ", errors.Take(3)), "/settings/extensions"));
        return rows;
    }

    private UpdateRow Vulnerabilities()
    {
        if (!vulnerabilities.Enabled) return new("vulnerabilities", "CVE", "Schwachstellen-Daten", "", "", "off", "Das Laden der Schwachstellen-Daten ist ausgeschaltet.", "/settings/data#schwachstellen");
        vulnerabilities.Refresh();
        return new("vulnerabilities", "CVE", "Schwachstellen-Daten", "", "", "loading", "Neue Einträge lädt Bastion jetzt im Hintergrund.", "/settings/data#schwachstellen");
    }

    private UpdateRow Geo()
    {
        geo.Refresh();
        return new("geo", "DB-IP, GeoNames", "Standortdaten für die Weltkarte", geo.Sources.Max(s => s.Month) is { } m ? $"{m:MM.yyyy}" : "", "", "loading", "Eine neuere Ausgabe lädt Bastion jetzt im Hintergrund.", "/settings/map");
    }
}
