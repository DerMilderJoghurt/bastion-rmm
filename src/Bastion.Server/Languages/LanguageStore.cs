using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Languages;

/// <summary>Eine Sprachdatei, wie man sie herunter- und hochlädt. Links steht der deutsche Text, rechts die Übersetzung.</summary>
public sealed record LanguageFile(string Language, string Name, string? Locale, Dictionary<string, string> Texts);

/// <summary>Stand einer Sprache für die Einstellungen.</summary>
/// <param name="Own">Einträge aus einer hochgeladenen Datei.</param>
/// <param name="Missing">Texte ohne Übersetzung, sie bleiben deutsch.</param>
public sealed record LanguageState(Language Language, bool BuiltIn, int Own, IReadOnlyList<string> Missing, DateTimeOffset? Uploaded, string? By);

/// <summary>Alle Sprachen der Weboberfläche und wer welche benutzt (ab 0.73.0). Deutsch ist fest eingebaut, Englisch liegt bei, weitere kommen als Datei dazu.</summary>
public sealed partial class LanguageStore
{
    /// <summary>Standardsprache „wie im Browser eingestellt“.</summary>
    public const string Browser = "auto";
    /// <summary>Zuletzt gewählte Sprache dieses Browsers, für die Anmeldeseite und in der Demo.</summary>
    public const string Cookie = "bastion.lang";
    public const int MaxFile = 8 * 1024 * 1024;
    private const int MaxText = 8000;
    private const string FileKey = "language.file.", DefaultKey = "language.default", DatesKey = "language.dates";

    private sealed record Upload(LanguageFile File, DateTimeOffset At, string By);
    private sealed record Choice(string? Language, string? Dates);

    [GeneratedRegex("^[a-z]{2,3}(-[a-zA-Z]{2,8})?$")] private static partial Regex CodePattern();
    [GeneratedRegex(@"\{\d+\}")] private static partial Regex Slot();
    [GeneratedRegex("<[A-Za-z/!]")] private static partial Regex Markup();

    // Steht vor English: Die Datei wird schon beim Anlegen der Klasse gelesen.
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly LanguageFile English = Read(typeof(LanguageStore).Assembly.GetManifestResourceStream("language-en")!);
    /// <summary>Alle Texte des Programms, auf Deutsch.</summary>
    public static readonly FrozenSet<string> Known = English.Texts.Keys.ToFrozenSet(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<Guid, Choice> _users = new();
    private volatile IReadOnlyDictionary<string, Language> _all = Build([], []);
    private volatile IReadOnlyDictionary<string, Upload> _uploads = new Dictionary<string, Upload>();
    private volatile IReadOnlyList<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> _sensors = [];

    /// <summary>Kennung der Standardsprache oder <see cref="Browser"/>.</summary>
    public string Default { get; private set; } = Language.GermanCode;
    /// <summary>Schreibweise des Datums, wenn ein Benutzer keine gewählt hat. Leer = passend zur Sprache.</summary>
    public string DefaultDates { get; private set; } = "";

    /// <summary>Deutsch zuerst, dann nach Name.</summary>
    public IReadOnlyList<Language> All => [.. _all.Values.OrderByDescending(l => l.IsGerman).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
    public Language? Find(string? code) => code is not null && _all.TryGetValue(code, out var found) ? found : null;

    /// <summary>Sensoren bringen ihre Übersetzungen selbst mit (ab 0.76.0), auch solche, die erst später dazukommen.</summary>
    public void UseSensors(IEnumerable<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> texts)
    {
        _sensors = [.. texts];
        _all = Build([.. _uploads.Values], _sensors);
    }

    private static Dictionary<string, Language> Build(IReadOnlyCollection<Upload> uploads, IReadOnlyList<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> sensors)
    {
        var all = new Dictionary<string, Language>(StringComparer.OrdinalIgnoreCase) { [Language.GermanCode] = Language.German };
        foreach (var file in uploads.Select(u => u.File).Append(English).DistinctBy(f => f.Language))
        {
            // Eigene Texte gehen vor, der Rest kommt weiter aus der mitgelieferten Datei.
            var texts = file.Language == English.Language ? new Dictionary<string, string>(English.Texts, StringComparer.Ordinal) : new(StringComparer.Ordinal);
            foreach (var (key, value) in file.Texts) if (value.Length > 0) texts[key] = value;
            foreach (var (key, value) in sensors.SelectMany(s => s.GetValueOrDefault(file.Language) ?? new Dictionary<string, string>())) if (value is { Length: > 0 } && IsSafe(key, value)) texts.TryAdd(key, value);
            // Rechte heißen in Meldungen „Thema: Recht“ (ab 0.107.0). Beide Teile stehen einzeln in der Sprachdatei.
            foreach (var right in Users.PermissionCatalog.All)
                if (texts.GetValueOrDefault(right.Topic) is { Length: > 0 } topic && texts.GetValueOrDefault(right.Label) is { Length: > 0 } label) texts.TryAdd(right.Name, $"{topic}: {label}");
            all[file.Language] = new Language(file.Language, file.Name, LocaleOf(file), texts);
        }
        return all;
    }

    private static string LocaleOf(LanguageFile file)
    {
        try { return CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(file.Locale) ? file.Language : file.Locale).Name; }
        catch (CultureNotFoundException) { return "en-GB"; }
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("language.")).ToListAsync(ct);
        Default = rows.Find(r => r.Key == DefaultKey)?.Value is { Length: > 0 } code ? code : Language.GermanCode;
        DefaultDates = rows.Find(r => r.Key == DatesKey)?.Value ?? "";
        var uploads = new Dictionary<string, Upload>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Where(r => r.Key.StartsWith(FileKey, StringComparison.Ordinal)))
            if (JsonSerializer.Deserialize<Upload>(row.Value, Format) is { } upload) uploads[upload.File.Language] = upload;
        Use(uploads);
        _users.Clear();
        foreach (var u in await db.Users.AsNoTracking().Where(u => u.Language != null || u.DateFormat != null).Select(u => new { u.Id, u.Language, u.DateFormat }).ToListAsync(ct)) _users[u.Id] = new(u.Language, u.DateFormat);
    }

    private void Use(Dictionary<string, Upload> uploads)
    {
        _uploads = uploads;
        _all = Build(uploads.Values, _sensors);
    }

    // ---- Wer sieht was ----
    public void SetUser(Guid id, string? language, string? dates)
    {
        if (language is null && dates is null) _users.TryRemove(id, out _);
        else _users[id] = new(language, dates);
    }

    /// <summary>Sprache einer Anfrage: eigene Wahl, sonst die dieses Browsers, sonst die Vorgabe.</summary>
    public Speech For(HttpContext http, bool demo = false)
    {
        var own = !demo && UserAccess.GetUserId(http.User) is { } id && _users.TryGetValue(id, out var choice) ? choice : null;
        var signedIn = http.User.Identity?.IsAuthenticated == true;
        var language = Find(own?.Language)
            ?? (demo || !signedIn ? Find(http.Request.Cookies[Cookie]) : null)
            ?? (demo || Default == Browser ? FromBrowser(http.Request) : Find(Default))
            ?? Language.German;
        return new(language, DateStyle.For(own?.Dates ?? (DefaultDates.Length > 0 ? DefaultDates : null), language));
    }

    private Language FromBrowser(HttpRequest request)
    {
        foreach (var wish in request.GetTypedHeaders().AcceptLanguage.OrderByDescending(l => l.Quality ?? 1).Select(l => l.Value.ToString()))
            if ((Find(wish) ?? Find(wish.Split('-')[0])) is { } found) return found;
        return Find("en") ?? Language.German;
    }

    /// <summary>Damit die Anmeldeseite beim nächsten Mal in derselben Sprache kommt.</summary>
    public static void Remember(HttpContext http, Language language)
        => http.Response.Cookies.Append(Cookie, language.Code, new CookieOptions { MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax, HttpOnly = true, Secure = http.Request.IsHttps, Path = "/", IsEssential = true });

    // ---- Einstellungen ----
    public bool IsValidDefault(string? language, string? dates) => (language == Browser || Find(language) is not null) && (string.IsNullOrEmpty(dates) || DateStyle.All.Any(d => d.Key == dates));

    public async Task SaveAsync(BastionDbContext db, string language, string dates, CancellationToken ct)
    {
        await PutAsync(db, DefaultKey, language, ct);
        await PutAsync(db, DatesKey, dates, ct);
        await db.SaveChangesAsync(ct);
        (Default, DefaultDates) = (language, dates);
    }

    private static async Task PutAsync(BastionDbContext db, string key, string value, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
        row.Value = value;
    }

    /// <summary>Nur was hier hochgeladen wurde, null = nichts.</summary>
    public LanguageFile? Uploaded(string code) => _uploads.GetValueOrDefault(code)?.File;

    public LanguageState State(Language language)
    {
        var upload = _uploads.GetValueOrDefault(language.Code);
        var texts = upload?.File.Texts;
        IReadOnlyList<string> missing = language.IsGerman ? [] : [.. Known.Where(k => !(texts?.GetValueOrDefault(k) is { Length: > 0 }) && !(language.Code == English.Language && English.Texts[k].Length > 0)).Order(StringComparer.CurrentCultureIgnoreCase)];
        return new(language, language.IsGerman || language.Code == English.Language, texts?.Count(t => t.Value.Length > 0) ?? 0, missing, upload?.At, upload?.By);
    }

    // ---- Dateien ----

    private static LanguageFile Read(Stream stream)
    {
        using (stream) return JsonSerializer.Deserialize<LanguageFile>(stream, Format)!;
    }

    /// <summary>Sprachdatei zum Bearbeiten: alle Texte in fester Reihenfolge, was fehlt, steht mit leerem Wert da.</summary>
    /// <param name="code">null = leere Vorlage für eine neue Sprache.</param>
    public byte[]? Export(string? code)
    {
        if (code is null) return JsonSerializer.SerializeToUtf8Bytes(new LanguageFile("", "", "", Known.Order(StringComparer.Ordinal).ToDictionary(k => k, _ => "")), Format);
        if (Find(code) is not { IsGerman: false } language) return null;
        return JsonSerializer.SerializeToUtf8Bytes(new LanguageFile(language.Code, language.Name, language.Locale, Known.Order(StringComparer.Ordinal).ToDictionary(k => k, k => Raw(language.Code, k) ?? "")), Format);
    }

    private string? Raw(string code, string key)
        => _uploads.GetValueOrDefault(code)?.File.Texts.GetValueOrDefault(key) is { Length: > 0 } own ? own : code == English.Language ? English.Texts.GetValueOrDefault(key) : null;

    /// <summary>Prüft eine hochgeladene Datei.</summary>
    /// <returns>Datei nur mit brauchbaren Einträgen, oder der Grund, warum sie nicht geht; dazu Texte, die nicht übernommen werden.</returns>
    public static (LanguageFile? File, string? Error, IReadOnlyList<string> Skipped) Check(ReadOnlySpan<byte> json)
    {
        LanguageFile? file;
        try { file = JsonSerializer.Deserialize<LanguageFile>(json.StartsWith("\uFEFF"u8) ? json[3..] : json, Format); }
        catch (JsonException ex) { return (null, ex.LineNumber is { } line ? $"Die Datei ist kein gültiges JSON, Fehler in Zeile {line + 1}." : "Die Datei ist kein gültiges JSON.", []); }
        if (file?.Texts is null || file.Language is null) return (null, "Das ist keine Sprachdatei. Lade am besten zuerst eine Vorlage herunter.", []);
        var code = file.Language.Trim();
        if (!CodePattern().IsMatch(code)) return (null, "In „language“ fehlt die Kennung der Sprache, zum Beispiel „fr“ oder „nl“.", []);
        if (code == Language.GermanCode) return (null, "Deutsch ist fest eingebaut und lässt sich nicht ersetzen.", []);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var skipped = new List<string>();
        foreach (var (key, value) in file.Texts)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (Known.Contains(key) && IsSafe(key, value)) texts[key] = value;
            else skipped.Add(key);
        }
        if (texts.Count == 0) return (null, "In der Datei steht keine einzige Übersetzung.", skipped);
        var name = string.IsNullOrWhiteSpace(file.Name) ? code : file.Name.Trim();
        return (new(code, name.Length > 40 ? name[..40] : name, file.Locale, texts), null, skipped);
    }

    /// <summary>Gleiche Platzhalter und kein HTML: Der Text landet auch in Seiten und Skripten.</summary>
    internal static bool IsSafe(string key, string value)
        => value.Length <= MaxText && Slots(key).SetEquals(Slots(value)) && !"<>\"".Any(c => value.Contains(c) && !key.Contains(c)) && !Markup().IsMatch(value) && !value.Any(c => char.IsControl(c) && c != '\n');

    private static HashSet<string> Slots(string text) => [.. Slot().Matches(text).Select(m => m.Value)];

    public async Task UploadAsync(BastionDbContext db, LanguageFile file, string by, CancellationToken ct)
    {
        var upload = new Upload(file, DateTimeOffset.UtcNow, by);
        await PutAsync(db, FileKey + file.Language, JsonSerializer.Serialize(upload, Format), ct);
        await db.SaveChangesAsync(ct);
        Use(new(_uploads, StringComparer.OrdinalIgnoreCase) { [file.Language] = upload });
    }

    /// <summary>Nimmt die hochgeladene Datei weg. Wer die Sprache benutzt hat, bekommt danach die Vorgabe, bei Englisch die mitgelieferte.</summary>
    public async Task<bool> RemoveAsync(BastionDbContext db, string code, CancellationToken ct)
    {
        if (!_uploads.ContainsKey(code)) return false;
        await db.Settings.Where(s => s.Key == FileKey + code).ExecuteDeleteAsync(ct);
        var rest = new Dictionary<string, Upload>(_uploads, StringComparer.OrdinalIgnoreCase);
        rest.Remove(code);
        Use(rest);
        if (Default != Browser && Find(Default) is null) await SaveAsync(db, Language.GermanCode, DefaultDates, ct);
        return true;
    }
}
