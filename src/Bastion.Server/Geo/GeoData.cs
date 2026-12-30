using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using MaxMind.Db;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Geo;

/// <summary>Wie Bastion den Ort eines Geräts bestimmt (Einstellungen, Weltkarte). Von Hand gesetzt gilt immer.</summary>
/// <param name="Roaming">Notebooks an einem anderen Anschluss dort zeigen, wo sie gerade sind.</param>
/// <param name="Streets">Der Browser lädt beim Hineinzoomen Bilder von openstreetmap.org.</param>
/// <param name="Provider">Zu öffentlichen Adressen den Internetanbieter zeigen (ab 0.71.0).</param>
public sealed record GeoRules(bool Address = true, bool Ip = true, bool Roaming = false, bool Streets = false, bool Provider = true);

/// <summary>Wann Bastion nach neuen Ortsdaten sieht (ab 0.89.0). Neue gibt es einmal im Monat.</summary>
/// <param name="Hours">Abstand, wenn keine Uhrzeit gewählt ist.</param>
/// <param name="At">Uhrzeit wie „04:30“; leer = im Abstand von <paramref name="Hours"/>.</param>
/// <param name="Days">Wochentage zur Uhrzeit, Bit 0 = Sonntag.</param>
public sealed record GeoTiming(bool Auto = true, int Hours = 6, string At = "", int Days = GeoTiming.EveryDay)
{
    public const int EveryDay = 127, MaxHours = 24 * 31;
    public static readonly int[] Choices = [6, 12, 24, 72, 168];
    /// <summary>Montag zuerst.</summary>
    public static readonly (DayOfWeek Day, string Label)[] Week =
        [(DayOfWeek.Monday, "Mo"), (DayOfWeek.Tuesday, "Di"), (DayOfWeek.Wednesday, "Mi"), (DayOfWeek.Thursday, "Do"), (DayOfWeek.Friday, "Fr"), (DayOfWeek.Saturday, "Sa"), (DayOfWeek.Sunday, "So")];

    public bool On(DayOfWeek day) => (Days >> (int)day & 1) == 1;
    private TimeOnly? Clock => TimeOnly.TryParseExact(At, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    [System.Text.Json.Serialization.JsonIgnore] public bool Valid => Hours is >= 1 and <= MaxHours && (At.Length == 0 || Clock is not null && Days is > 0 and <= EveryDay);

    /// <summary>Nächster Zeitpunkt nach <paramref name="since"/>, null = nie von selbst.</summary>
    public DateTimeOffset? Next(DateTimeOffset since, TimeZoneInfo zone)
    {
        if (!Auto) return null;
        if (Clock is not { } clock) return since.AddHours(Hours);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(since, zone).DateTime);
        for (var i = 0; i <= 7; i++)
        {
            var local = today.AddDays(i).ToDateTime(clock);
            // Bei der Umstellung auf Sommerzeit gibt es eine Stunde nicht.
            if (zone.IsInvalidTime(local)) local = local.AddHours(1);
            var next = new DateTimeOffset(local, zone.GetUtcOffset(local));
            if (On(local.DayOfWeek) && next > since) return next;
        }
        return null;
    }

    [System.Text.Json.Serialization.JsonIgnore] public string Text => !Auto ? "nur von Hand" : Clock is null ? $"alle {Users.AccessRules.Span(Hours * 60)}" : Days == EveryDay ? $"täglich um {At} Uhr" : $"{string.Join(", ", Week.Where(w => On(w.Day)).Select(w => w.Label))} um {At} Uhr";
}

/// <param name="Name">Wem das Netz gehört, zum Beispiel „Deutsche Telekom AG“.</param>
/// <param name="Asn">Nummer des Netzes im Internet.</param>
public sealed record IpProvider(string Name, long Asn);

/// <param name="Month">Stand der Daten, null = noch nicht geladen.</param>
public sealed record GeoSource(string Label, string From, string Url, DateOnly? Month, string? Error, bool Loading, bool On);

/// <summary>
/// Ortsdaten für die Weltkarte (ab 0.70.4). Der Server lädt sie selbst in sein Datenverzeichnis und sucht nur dort: Keine Adresse eines Geräts geht nach außen.
/// Die Dateien gehören weder ins Repository noch ins Image, sie haben eigene Lizenzen (DB-IP und GeoNames, CC BY 4.0 mit Nennung).
/// </summary>
public sealed class GeoData(IServiceScopeFactory scopes, IHttpClientFactory http, IOptions<TlsOptions> tls, IWebHostEnvironment web, TimeProvider time, ILogger<GeoData> logger) : BackgroundService
{
    public const string HttpClientName = "geo";
    private const string Key = "map.rules", TimingKey = "map.timing";
    private const long MaxBytes = 1L << 30;
    /// <summary>Diese Länder sind immer da, weitere kommen mit den Kunden dort dazu.</summary>
    private static readonly string[] Always = ["DE", "AT", "CH"];
    private static readonly TimeSpan Retry = TimeSpan.FromHours(3);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly ConcurrentDictionary<string, PostalCodes> _zips = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, GeoPoint?> _ips = new(), _addresses = new();
    private readonly ConcurrentDictionary<string, IpProvider?> _providers = new();
    private readonly ConcurrentDictionary<IPAddress, string> _lands = new();
    private readonly Lazy<IReadOnlyList<City>> _cities = new(() => Cities(Path.Combine(web.WebRootPath ?? "wwwroot", "lib", "naturalearth", "places.json")));
    private volatile Reader? _reader, _asnReader;
    private volatile GeoRules _rules = new();
    private volatile string? _running, _ipError, _zipError, _asnError;
    private volatile bool _force, _countries, _round;
    private DateOnly? _ipMonth, _asnMonth;
    private volatile GeoTiming _timing = new();
    private DateTimeOffset _checked = time.GetUtcNow();

    public GeoTiming Timing => _timing;
    /// <summary>Wann Bastion von selbst wieder nachsieht.</summary>
    public DateTimeOffset? Next => _timing.Next(_checked, TimeZoneInfo.Local);

    public GeoRules Rules => _rules;
    /// <summary>Die Länderregel der Anmeldung braucht die IP-Adressen auch dann, wenn die Weltkarte sie nicht benutzt (ab 0.89.0).</summary>
    public bool CountryRule { get => _countries; set { if (_countries == value) return; _countries = value; if (value && _reader is null) Wake(); } }
    private bool WantsIp => _rules.Ip || _countries;
    public bool Running => _running is not null;
    /// <summary>Ein Lauf ist unterwegs oder beginnt gleich.</summary>
    public bool Busy => _force || _round;
    private string Folder => Path.Combine(tls.Value.DataDirectory, "geo");

    /// <summary>Größere Städte weltweit aus Natural Earth, liegen Bastion bei.</summary>
    internal sealed record City(string Name, string English, string Country, double Lat, double Lon, string Region);

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromMinutes(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    // ---- Einstellungen ----
    public async Task LoadAsync(BastionDbContext db)
    {
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync() is { } json) _rules = JsonSerializer.Deserialize<GeoRules>(json) ?? new(); }
        catch (JsonException) { }
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == TimingKey).Select(s => s.Value).FirstOrDefaultAsync() is { } json && JsonSerializer.Deserialize<GeoTiming>(json) is { Valid: true } timing) _timing = timing; }
        catch (JsonException) { }
    }

    public async Task SaveTimingAsync(BastionDbContext db, GeoTiming timing, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == TimingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = TimingKey });
        row.Value = JsonSerializer.Serialize(timing);
        await db.SaveChangesAsync(ct);
        _timing = timing;
        Wake();
    }

    public async Task SaveAsync(BastionDbContext db, GeoRules rules, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(rules);
        await db.SaveChangesAsync(ct);
        _rules = rules;
        Wake();
    }

    public void Refresh() { _force = true; Wake(); }
    /// <summary>Ein neuer Kunde kann in einem Land sitzen, dessen Postleitzahlen noch fehlen.</summary>
    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    public IReadOnlyList<GeoSource> Sources =>
    [
        new("IP-Adressen und Orte", "DB-IP City Lite", "https://db-ip.com", _ipMonth, _ipError, _running == "ip", WantsIp),
        new("Internetanbieter", "DB-IP ASN Lite", "https://db-ip.com", _asnMonth, _asnError, _running == "asn", _rules.Provider),
        new("Postleitzahlen", "GeoNames", "https://www.geonames.org", ZipMonth(), _zipError, _running == "zip", true),
    ];

    private DateOnly? ZipMonth()
    {
        var files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "zip-*.txt") : [];
        return files.Length == 0 ? null : DateOnly.FromDateTime(files.Min(File.GetLastWriteTimeUtc));
    }

    // ---- Nachschlagen ----
    /// <summary>Ungefährer Ort einer öffentlichen Adresse, oft nur die nächste größere Stadt.</summary>
    public GeoPoint? OfIp(string? address)
    {
        if (address is null || _reader is not { } reader || !IPAddress.TryParse(address, out var ip)) return null;
        if (_ips.Count > 20000) _ips.Clear();
        return _ips.GetOrAdd(address, _ =>
        {
            try { return reader.Find<Dictionary<string, object>>(ip) is { } found ? Parse(found) : null; }
            catch (Exception ex) when (ex is InvalidDatabaseException or ArgumentException) { return null; }
        });
    }

    /// <summary>Kürzel des Landes einer öffentlichen Adresse (ab 0.89.0), null = nicht bekannt. Anders als <see cref="OfIp"/> genügt dafür ein Eintrag ohne Ort.</summary>
    public string? CountryOf(IPAddress address)
    {
        if (_reader is not { } reader) return null;
        // Bei vielen fremden Adressen, etwa während eines Angriffs, soll der Zwischenspeicher nicht wachsen.
        if (_lands.Count > 20000) _lands.Clear();
        return _lands.GetOrAdd(address, ip =>
        {
            try { return reader.Find<Dictionary<string, object>>(ip) is { } found ? ParseCountry(found) ?? "" : ""; }
            catch (Exception ex) when (ex is InvalidDatabaseException or ArgumentException) { return ""; }
        }) is { Length: > 0 } code ? code : null;
    }

    internal static string? ParseCountry(Dictionary<string, object> found)
        => ((found.GetValueOrDefault("country") as Dictionary<string, object>)?.GetValueOrDefault("iso_code") ?? found.GetValueOrDefault("country_code")) is string { Length: 2 } code ? code.ToUpperInvariant() : null;

    /// <summary>Ist die Datenbank mit den Ländern geladen, und von welchem Monat?</summary>
    public (bool Ready, DateOnly? Month, string? Error, bool Loading) Countries => (_reader is not null, _ipMonth, _ipError, _running == "ip");

    /// <summary>Internetanbieter einer öffentlichen Adresse, null = nicht bekannt.</summary>
    public IpProvider? ProviderOf(string? address)
    {
        if (address is null || !_rules.Provider || _asnReader is not { } reader || !IPAddress.TryParse(address, out var ip)) return null;
        if (_providers.Count > 20000) _providers.Clear();
        return _providers.GetOrAdd(address, _ =>
        {
            try { return reader.Find<Dictionary<string, object>>(ip) is { } found ? ParseProvider(found) : null; }
            catch (Exception ex) when (ex is InvalidDatabaseException or ArgumentException) { return null; }
        });
    }

    internal static IpProvider? ParseProvider(Dictionary<string, object> found)
        => found.GetValueOrDefault("autonomous_system_organization") is string { Length: > 0 } name
            ? new(Bastion.Shared.Contracts.CleanText.Of(name) ?? name, found.GetValueOrDefault("autonomous_system_number") is { } n && long.TryParse(Convert.ToString(n, CultureInfo.InvariantCulture), out var asn) ? asn : 0) : null;

    /// <summary>Warum bei dieser Adresse kein Anbieter steht.</summary>
    public string NoProvider(string? address)
        => address is null ? "Ohne öffentliche IP lässt sich der Anbieter nicht bestimmen." : _asnReader is not null ? "Zu dieser Adresse kennt die Datenbank keinen Anbieter."
            : _asnError is { } error ? $"Die Datenbank der Anbieter ließ sich nicht laden: {error} Bastion versucht es alle {Retry.TotalHours:0} Stunden wieder." : "Bastion lädt die Datenbank der Anbieter gerade, das dauert nach dem Start etwa eine Minute.";

    /// <summary>Versteht den Aufbau von DB-IP und MaxMind (verschachtelt) und den flachen aus einem Nachbau.</summary>
    internal GeoPoint? Parse(Dictionary<string, object> found)
    {
        static object? At(object? o, params string[] path) { foreach (var p in path) o = (o as Dictionary<string, object>)?.GetValueOrDefault(p); return o; }
        static double? Number(object? o) => o is null ? null : Convert.ToDouble(o, CultureInfo.InvariantCulture);
        var lat = Number(At(found, "location", "latitude") ?? found.GetValueOrDefault("latitude"));
        var lon = Number(At(found, "location", "longitude") ?? found.GetValueOrDefault("longitude"));
        if (lat is not { } a || lon is not { } b || a == 0 && b == 0 || Math.Abs(a) > 90 || Math.Abs(b) > 180) return null;
        var country = (At(found, "country", "iso_code") ?? found.GetValueOrDefault("country_code")) as string;
        var name = At(found, "city", "names", "de") as string ?? (At(found, "city", "names", "en") ?? found.GetValueOrDefault("city")) as string ?? "";
        return new(a, b, German(name.Split(" (")[0], country, a, b), country, "ip");
    }

    /// <summary>Die Datenbank kennt nur englische Namen: „Munich“ → „München“.</summary>
    private string German(string name, string? country, double lat, double lon)
        => _cities.Value.FirstOrDefault(c => c.English == name && c.Country == country && PostalCodes.Km(c.Lat, c.Lon, lat, lon) < 60)?.Name ?? name;

    /// <param name="address">Adresse des Standorts als freier Text.</param>
    /// <param name="country">Land aus den Stammdaten, gilt, wenn die Adresse selbst keines nennt.</param>
    public GeoPoint? OfAddress(string? address, string? country)
    {
        if (string.IsNullOrWhiteSpace(address) || _zips.IsEmpty) return null;
        if (_addresses.Count > 20000) _addresses.Clear();
        return _addresses.GetOrAdd($"{country}\n{address}", _ => FindAddress(address, country));
    }

    private GeoPoint? FindAddress(string address, string? country)
    {
        var parts = address.Split(['\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var known = parts.Select(GeoCountries.Code).LastOrDefault(c => c is not null) ?? GeoCountries.Code(country);
        // Die Postleitzahl steht meist hinten, vorne eher die Hausnummer.
        foreach (var (zip, sign) in PostalCodes.Candidates(address).Reverse())
        {
            var land = sign ?? known;
            if (land is not null) { if (_zips.GetValueOrDefault(land)?.ByZip(zip, address, sure: true) is { } hit) return hit; }
            else if (Always.Concat(_zips.Keys).Distinct().Select(c => _zips.GetValueOrDefault(c)?.ByZip(zip, address, sure: false)).FirstOrDefault(p => p is not null) is { } named) return named;
        }
        // Ohne Postleitzahl zählt der Ort, aber nur als eigener Teil der Adresse.
        var lands = known is not null ? [known] : Always;
        return parts.Reverse().Where(p => GeoCountries.Code(p) is null).Select(p => lands.Select(c => _zips.GetValueOrDefault(c)?.ByName(p)).FirstOrDefault(x => x is not null)).FirstOrDefault(x => x is not null);
    }

    /// <summary>Suche nach Postleitzahl oder Ort im Dialog „Ort festlegen“.</summary>
    public IReadOnlyList<GeoHit> Search(string query, int max = 8)
    {
        var text = PostalCodes.Fold(query);
        if (text.Length < 2) return [];
        var hits = Always.Concat(_zips.Keys.Except(Always).Order()).Select(c => _zips.GetValueOrDefault(c)).OfType<PostalCodes>()
            .SelectMany(z => z.Search(query).Take(max * 3).Select(r => new GeoHit($"{r.Zip} {r.Place}", Join(r.Region, z.Country), r.Lat, r.Lon, r.Place, z.Country))).ToList();
        var cities = _cities.Value.Where(c => PostalCodes.Fold(c.Name).StartsWith(text, StringComparison.Ordinal) || PostalCodes.Fold(c.English).StartsWith(text, StringComparison.Ordinal))
            .Take(max).Select(c => new GeoHit(c.Name, Join(c.Region, c.Country), c.Lat, c.Lon, c.Name, c.Country)).ToList();
        // Eine Stadt mit vielen Postleitzahlen soll die Liste nicht füllen: zuerst die Stadt, dann je Ort höchstens drei.
        var some = hits.GroupBy(h => (h.Place, h.Sub)).SelectMany(g => g.Take(char.IsDigit(text[0]) ? max : 3));
        return [.. cities.Concat(some).Take(max)];
        static string Join(string region, string country) => string.Join(", ", new[] { region, GeoCountries.Name(country) }.Where(x => x.Length > 0));
    }

    /// <summary>Wie der Ort an dieser Stelle heißt, null = nichts in der Nähe.</summary>
    public GeoHit? Near(double lat, double lon)
    {
        var zip = _zips.Values.Select(z => (z.Country, Near: z.Near(lat, lon))).Where(x => x.Near is { Km: < 15 }).OrderBy(x => x.Near!.Value.Km).FirstOrDefault();
        if (zip.Near is { } n) return new($"{n.Row.Zip} {n.Row.Place}", string.Join(", ", new[] { n.Row.Region, GeoCountries.Name(zip.Country) }.Where(x => x.Length > 0)), lat, lon, n.Row.Place, zip.Country);
        var city = _cities.Value.Count == 0 ? null : _cities.Value.MinBy(c => PostalCodes.Km(c.Lat, c.Lon, lat, lon));
        return city is not null && PostalCodes.Km(city.Lat, city.Lon, lat, lon) < 150 ? new($"Nähe {city.Name}", GeoCountries.Name(city.Country), lat, lon, $"Nähe {city.Name}", city.Country) : null;
    }

    private static IReadOnlyList<City> Cities(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            return [.. doc.RootElement.EnumerateArray().Select(r => new City(r[0].GetString()!, r[1].GetString() is { Length: > 0 } e ? e : r[0].GetString()!, r[2].GetString()!, r[3].GetDouble(), r[4].GetDouble(), r[6].GetString()!))];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    // ---- Laden ----
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            OpenStored();
            await Task.Delay(TimeSpan.FromSeconds(30), time, stoppingToken);
            DateTimeOffset retry = default;
            var woken = true;
            while (true)
            {
                var (force, now, timing) = (_force, time.GetUtcNow(), _timing);
                (_round, _force) = (force, false);
                var failed = _ipError is not null || _zipError is not null || _asnError is not null;
                var due = force || Next <= now || timing.Auto && failed && now >= retry;
                // Geweckt heißt: Ein neuer Kunde oder eine geänderte Einstellung braucht vielleicht Daten, die noch ganz fehlen.
                if (due || woken && timing.Auto && (!failed || now >= retry))
                {
                    _round = true;
                    try { await RoundAsync(force, stoppingToken, renew: due); }
                    finally { _round = false; }
                    now = time.GetUtcNow();
                    if (due) _checked = now;
                    retry = now + Retry;
                    failed = _ipError is not null || _zipError is not null || _asnError is not null;
                }
                var wait = (Next is { } next && !(failed && retry < next) ? next : timing.Auto && failed ? retry : now.AddDays(1)) - now;
                woken = await _wake.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 1, 86400)), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Was ein früherer Lauf schon geladen hat, gilt sofort nach dem Start.</summary>
    internal void OpenStored()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.GetFiles(Folder, "dbip-*.mmdb").OrderDescending())
            try { UseIp(file); break; }
            catch (Exception ex) when (ex is InvalidDatabaseException or IOException or UnauthorizedAccessException) { logger.LogWarning("Ortsdatenbank {File} nicht lesbar: {Message}", Path.GetFileName(file), ex.Message); }
        foreach (var file in Directory.GetFiles(Folder, "asn-*.mmdb").OrderDescending())
            try { UseAsn(file); break; }
            catch (Exception ex) when (ex is InvalidDatabaseException or IOException or UnauthorizedAccessException) { logger.LogWarning("Datenbank der Internetanbieter {File} nicht lesbar: {Message}", Path.GetFileName(file), ex.Message); }
        foreach (var file in Directory.GetFiles(Folder, "zip-??.txt"))
            try { UseZip(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Postleitzahlen {File} nicht lesbar: {Message}", Path.GetFileName(file), ex.Message); }
    }

    private void UseIp(string file)
    {
        // Die Datei bleibt auf der Platte und wird nur eingeblendet, sie ist über 100 MB groß.
        var reader = new Reader(file, FileAccessMode.MemoryMapped);
        // Eine laufende Abfrage kann den alten Leser noch benutzen, ihn räumt die Speicherverwaltung weg.
        _reader = reader;
        _ips.Clear();
        _lands.Clear();
        _ipMonth = MonthOf(file);
    }

    private void UseAsn(string file)
    {
        _asnReader = new Reader(file, FileAccessMode.MemoryMapped);
        _providers.Clear();
        _asnMonth = MonthOf(file);
    }

    /// <summary>„dbip-2026-01.mmdb“ und „asn-2026-01.mmdb“.</summary>
    private static DateOnly? MonthOf(string file)
        => Path.GetFileNameWithoutExtension(file) is { Length: > 7 } name && DateOnly.TryParseExact(name[^7..] + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? month : null;

    private void UseZip(string file)
    {
        using var text = new StreamReader(file);
        var country = Path.GetFileNameWithoutExtension(file)[4..].ToUpperInvariant();
        if (PostalCodes.Read(country, text) is { Count: > 0 } codes) _zips[country] = codes;
        _addresses.Clear();
    }

    /// <param name="renew">Auch nachsehen, ob es Neueres gibt. Sonst lädt Bastion nur, was ganz fehlt.</param>
    internal async Task RoundAsync(bool force, CancellationToken ct, bool renew = true)
    {
        if (renew || _ipMonth is null) _ipError = !WantsIp ? null : await TryAsync("ip", () => LoadMonthAsync("city", "dbip", _ipMonth, r => Parse(r) is not null, UseIp, ct), ct);
        if (renew || _asnMonth is null) _asnError = !_rules.Provider ? null : await TryAsync("asn", () => LoadMonthAsync("asn", "asn", _asnMonth, r => ParseProvider(r) is not null, UseAsn, ct), ct);
        _zipError = await TryAsync("zip", () => LoadZipsAsync(force, ct), ct);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        await db.GeoPins.IgnoreQueryFilters().Where(p => p.Scope == "site" ? !db.Sites.Any(s => s.Id == p.TargetId) : !db.Agents.Any(a => a.Id == p.TargetId) && !db.NetworkDevices.Any(d => d.Id == p.TargetId)).ExecuteDeleteAsync(ct);
    }

    private async Task<string?> TryAsync(string what, Func<Task> load, CancellationToken ct)
    {
        _running = what;
        try { Directory.CreateDirectory(Folder); await load(); return null; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning("Ortsdaten ({What}) nicht geladen: {Message}", what, ex.Message);
            return ex is HttpRequestException { StatusCode: { } code } ? $"Der Server der Quelle antwortet mit Fehler {(int)code}." : ex is HttpRequestException or TaskCanceledException ? "Die Quelle ist nicht erreichbar."
                : ex is IOException or UnauthorizedAccessException ? "Das Datenverzeichnis ist nicht beschreibbar oder voll." : "Die Datei war nicht lesbar.";
        }
        finally { _running = null; }
    }

    /// <param name="what">Name der Datenbank bei DB-IP.</param>
    /// <param name="prefix">Anfang des Dateinamens im Datenverzeichnis.</param>
    private async Task LoadMonthAsync(string what, string prefix, DateOnly? have, Func<Dictionary<string, object>, bool> valid, Action<string> use, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var month = new DateOnly(now.Year, now.Month, 1);
        if (have >= month) return;
        // In den ersten Tagen fehlt der neue Monat noch, dann genügt der vorige.
        foreach (var m in new[] { month, month.AddMonths(-1) })
        {
            if (have >= m) return;
            var stamp = m.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            using var response = await http.CreateClient(HttpClientName).GetAsync($"https://download.db-ip.com/free/dbip-{what}-lite-{stamp}.mmdb.gz", HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound && m == month) continue;
            response.EnsureSuccessStatusCode();
            var (file, temp) = (Path.Combine(Folder, $"{prefix}-{stamp}.mmdb"), Path.Combine(Folder, $"{prefix}.tmp"));
            await using (var packed = await response.Content.ReadAsStreamAsync(ct)) await using (var plain = new GZipStream(packed, CompressionMode.Decompress)) await SaveAsync(plain, temp, ct);
            // Erst austauschen, wenn sich die neue lesen lässt und eine bekannte Adresse findet.
            using (var reader = new Reader(temp, FileAccessMode.MemoryMapped))
                if (reader.Find<Dictionary<string, object>>(IPAddress.Parse("8.8.8.8")) is not { } probe || !valid(probe)) throw new InvalidDataException("Die Datei enthält nicht das Erwartete.");
            File.Move(temp, file, overwrite: true);
            use(file);
            foreach (var old in Directory.GetFiles(Folder, $"{prefix}-*.mmdb").Where(f => f != file)) File.Delete(old);
            logger.LogInformation("DB-IP {What} geladen, Stand {Month}", what, stamp);
            return;
        }
    }

    private async Task LoadZipsAsync(bool force, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var wanted = (await db.Customers.AsNoTracking().Select(c => c.Country).Union(db.Sites.AsNoTracking().Select(s => s.Country)).ToListAsync(ct)).Select(GeoCountries.Code).OfType<string>()
            .Concat((await db.Sites.AsNoTracking().Where(s => s.Address != "").Select(s => s.Address).ToListAsync(ct)).SelectMany(a => a.Split(['\n', ',', ';']).Select(GeoCountries.Code)).OfType<string>());
        var now = time.GetUtcNow();
        foreach (var country in Always.Concat(wanted).Distinct())
        {
            var file = Path.Combine(Folder, $"zip-{country}.txt");
            if (File.Exists(file) && now - File.GetLastWriteTimeUtc(file) < (force ? TimeSpan.FromDays(1) : TimeSpan.FromDays(30))) continue;
            using var response = await http.CreateClient(HttpClientName).GetAsync($"https://download.geonames.org/export/zip/{country}.zip", HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) continue; // nicht jedes Land hat Postleitzahlen
            response.EnsureSuccessStatusCode();
            var (packed, temp) = (Path.Combine(Folder, "zip.tmp"), Path.Combine(Folder, "zip-text.tmp"));
            await using (var body = await response.Content.ReadAsStreamAsync(ct)) await SaveAsync(body, packed, ct);
            await using (var archive = await ZipFile.OpenReadAsync(packed, ct))
            {
                if (archive.GetEntry($"{country}.txt") is not { } entry) throw new InvalidDataException("Die Datei enthält keine Postleitzahlen.");
                await using var text = await entry.OpenAsync(ct);
                await SaveAsync(text, temp, ct);
            }
            using (var text = new StreamReader(temp)) if (PostalCodes.Read(country, text).Count == 0) throw new InvalidDataException("Die Datei enthält keine Postleitzahlen.");
            File.Move(temp, file, overwrite: true);
            File.Delete(packed);
            UseZip(file);
            logger.LogInformation("Postleitzahlen für {Country} geladen", country);
        }
    }

    private static async Task SaveAsync(Stream from, string file, CancellationToken ct)
    {
        await using var to = File.Create(file);
        var buffer = new byte[128 * 1024];
        long all = 0;
        for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
        {
            if ((all += n) > MaxBytes) throw new InvalidDataException("Die Datei ist zu groß.");
            await to.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }
}
