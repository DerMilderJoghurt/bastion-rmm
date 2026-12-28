using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Branding;

/// <summary>Texte und Farbe des Brandings. Was leer ist, zeigt weiter Bastion.</summary>
/// <param name="Name">Oben und unten links, im Browser-Tab und auf der Anmeldeseite.</param>
/// <param name="Color">#rrggbb.</param>
/// <param name="AgentTitle">Titel des Agent-Fensters und Text am Symbol neben der Uhr.</param>
/// <param name="Opacity">Deckkraft des Anmeldefensters in Prozent.</param>
/// <param name="BackDark">Hintergrundfarbe im dunklen Design (ab 0.96.0), #rrggbb.</param>
/// <param name="BackLight">Hintergrundfarbe im hellen Design.</param>
/// <param name="Company">Firma für „Über …“ → „Kontakt“ (ab 0.98.0), wie auch Anschrift, E-Mail, Telefon und Webseite. Das Gerät bekommt sie nicht.</param>
/// <param name="Address">Anschrift, eine Zeile je Zeile.</param>
public sealed record BrandTexts(string Name = "", string Subtitle = "", string Color = "", string AgentTitle = "", string AgentSubtitle = "", int Opacity = BrandTexts.Solid,
    string BackDark = "", string BackLight = "", string Company = "", string Address = "", string Email = "", string Phone = "", string Website = "")
{
    public const int Solid = 100, MinOpacity = 40, MaxName = 40, MaxSubtitle = 60, MaxCompany = 120, MaxAddress = 300, MaxEmail = 200, MaxPhone = 40, MaxWebsite = 200, AddressLines = 5;

    public BrandTexts Clean() => new(Line(Name, MaxName), Line(Subtitle, MaxSubtitle), CompanyData.CleanColor(Color), Line(AgentTitle, MaxName), Line(AgentSubtitle, MaxSubtitle), Math.Clamp(Opacity, MinOpacity, Solid),
        CompanyData.CleanColor(BackDark), CompanyData.CleanColor(BackLight), Line(Company, MaxCompany), Lines(Address), ContactError(Email, "") is null ? Line(Email, MaxEmail) : "", Line(Phone, MaxPhone), WebAddress(Website) ?? "");

    /// <summary>Steht unter „Über …“ eine Karte „Kontakt“?</summary>
    [JsonIgnore] public bool HasContact => Company.Length + Address.Length + Email.Length + Phone.Length + Website.Length > 0;
    /// <summary>Webseite ohne „https://“, zum Anzeigen.</summary>
    [JsonIgnore] public string WebsiteLabel => Website[(Website.IndexOf("://", StringComparison.Ordinal) is >= 0 and var at ? at + 3 : 0)..].TrimEnd('/');
    /// <summary>Telefonnummer für einen Link, ohne Leerzeichen und Klammern.</summary>
    [JsonIgnore] public string PhoneLink => new([.. Phone.Where((c, i) => char.IsAsciiDigit(c) || c == '+' && i == 0)]);

    /// <returns>Was an E-Mail oder Webseite nicht stimmt, null = beides in Ordnung oder leer.</returns>
    public static string? ContactError(string? email, string? website)
    {
        var mail = (email ?? "").Trim();
        if (mail.Length > 0 && (mail.Any(c => char.IsWhiteSpace(c) || c is '<' or '>' or '"' or '?' or '&') || !System.Net.Mail.MailAddress.TryCreate(mail, out _))) return "Die E-Mail-Adresse muss so aussehen: support@beispiel.de.";
        return !string.IsNullOrWhiteSpace(website) && WebAddress(website) is null ? "Die Webseite muss so aussehen: https://www.beispiel.de." : null;
    }

    /// <summary>Nur Adressen, die ein Browser gefahrlos öffnen kann. Ohne Angabe ist https gemeint.</summary>
    private static string? WebAddress(string? text)
    {
        var address = Line(text, MaxWebsite);
        if (address.Length == 0) return "";
        if (!address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 && uri.Host.Contains('.') && !address.Any(c => char.IsWhiteSpace(c) || c is '"' or '<' or '>') ? address : null;
    }

    private static string Lines(string? text) => Validation.Clean(string.Join('\n', (text ?? "").ReplaceLineEndings("\n").Split('\n').Select(l => Line(l, MaxAddress)).Where(l => l.Length > 0).Take(AddressLines)), MaxAddress);

    private static string Line(string? text, int max) => Validation.Clean(string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), max);
}

/// <summary>Ein Bild im Speicher. Die Prüfsumme steht in der Adresse, damit Browser es behalten dürfen, bis es sich ändert.</summary>
public sealed record BrandImage(string Type, byte[] Data, string Hash);

/// <summary>Name, Farbe und Logo der eigenen Firma für Weboberfläche, Agent und Anmeldeseite (ab 0.70.3).</summary>
public sealed class BrandSettings
{
    public const string DefaultName = "Bastion RMM", DefaultSubtitle = "Konsole", DefaultAgentTitle = "Bastion Agent", DefaultColor = "#14b8a6", DefaultBackDark = "#0b0e10", DefaultBackLight = "#f4f6f7", DefaultLogo = "/img/logo.svg";
    private const string Key = "branding";
    /// <summary>Größere Logos bekommt das Gerät nicht, sie gehen mit jeder Verbindung hinaus.</summary>
    public const int MaxDeviceLogo = 300 * 1024;

    private sealed record State(BrandTexts Texts, IReadOnlyDictionary<string, BrandImage> Images);
    private volatile State _state = new(new(), new Dictionary<string, BrandImage>());

    public BrandTexts Texts => _state.Texts;
    public string Name => Texts.Name is { Length: > 0 } name ? name : DefaultName;
    public string Subtitle => Texts.Subtitle is { Length: > 0 } text ? text : DefaultSubtitle;

    /// <summary>Das Bild selbst, ohne Ersatz.</summary>
    public BrandImage? Image(string kind) => _state.Images.GetValueOrDefault(kind);
    /// <summary>Adresse des Bilds, null = keins hochgeladen.</summary>
    public string? Url(string kind) => Image(kind) is { } image ? $"/branding/{kind}?v={image.Hash}" : null;
    /// <summary>„Über Beispiel IT“, in der Sprache der Anfrage. „Über“ allein heißt auf Englisch je nach Stelle etwas anderes.</summary>
    public string About => Languages.Texts.Say("Über …").Replace("…", Name, StringComparison.Ordinal);

    /// <summary>Logo für einen Hintergrund. Gibt es nur eins von beiden, gilt es überall.</summary>
    public string Logo(bool dark) => Url(dark ? BrandImages.LogoDark : BrandImages.LogoLight) ?? Url(dark ? BrandImages.LogoLight : BrandImages.LogoDark) ?? DefaultLogo;

    /// <summary>Farben für die Seite, leer ohne eigene Farben.</summary>
    public string Css
    {
        get
        {
            // Beide Schemas immer zusammen: Was im dunklen steht, gilt über :root sonst auch im hellen.
            string dark = BrandColors.Css(true, Texts.Color, Texts.BackDark), light = BrandColors.Css(false, Texts.Color, Texts.BackLight);
            var css = (dark.Length == 0 ? "" : $":root:not([data-theme=\"light\"]),[data-theme=\"dark\"]{{{dark}}}") + (light.Length == 0 ? "" : $"[data-theme=\"light\"]{{{light}}}");
            if (Url(BrandImages.Login) is { } image) css += $"body.public{{--login-image:url(\"{image}\");--login-solid:{Texts.Opacity}%}}";
            return css;
        }
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        BrandTexts? texts = null;
        try { if (json is not null) texts = JsonSerializer.Deserialize<BrandTexts>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { }
        _state = new((texts ?? new()).Clean(), await db.BrandingImages.AsNoTracking().ToDictionaryAsync(i => i.Kind, i => new BrandImage(i.ContentType, i.Data, i.Hash), ct));
    }

    /// <param name="images">Neue Bilder, bereits geprüft; null = entfernen. Was fehlt, bleibt.</param>
    public async Task SaveAsync(BastionDbContext db, BrandTexts texts, IReadOnlyDictionary<string, (string Type, byte[] Data)?> images, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(texts.Clean(), JsonSerializerOptions.Web);
        var kinds = images.Keys.ToList();
        var now = await db.BrandingImages.Where(i => kinds.Contains(i.Kind)).ToDictionaryAsync(i => i.Kind, ct);
        foreach (var (kind, image) in images)
        {
            var old = now.GetValueOrDefault(kind);
            if (image is not { } next) { if (old is not null) db.BrandingImages.Remove(old); continue; }
            if (old is null) db.BrandingImages.Add(old = new BrandingImageEntity { Kind = kind });
            (old.ContentType, old.Data, old.Hash, old.UpdatedUtc) = (next.Type, next.Data, Convert.ToHexStringLower(SHA256.HashData(next.Data))[..16], DateTimeOffset.UtcNow);
        }
        await db.SaveChangesAsync(ct);
        await LoadAsync(db, ct);
    }

    // ---- Am Gerät ----

    /// <summary>Firma, Farbe und Logo (Base64), wie sie der Benutzer am Gerät sieht: erst das vom Kunden, sonst das Branding.</summary>
    public async Task<(string Company, string Color, string? Logo)> ForCustomerAsync(BastionDbContext db, CustomerEntity? customer, bool withLogo, CancellationToken ct)
    {
        byte[]? logo = customer is null || !withLogo ? null : await db.CustomerLogos.AsNoTracking()
            .Where(l => l.CustomerId == customer.Id && l.Data.Length <= MaxDeviceLogo && (l.ContentType == "image/png" || l.ContentType == "image/jpeg")).Select(l => l.Data).FirstOrDefaultAsync(ct);
        if (withLogo) logo ??= DeviceLogo;
        var company = CompanyData.Parse(customer?.CompanyJson);
        return (company.LegalName is { Length: > 0 } legal ? legal : customer?.Name ?? "", company.BrandColor is { Length: > 0 } color ? color : Texts.Color, logo is null ? null : Convert.ToBase64String(logo));
    }

    /// <summary>Das Gerät zeichnet Logos auf Weiß und kann nur PNG und JPEG. Passt keins davon, bleibt das Symbol für die Taskleiste.</summary>
    private byte[]? DeviceLogo => new[] { BrandImages.LogoLight, BrandImages.LogoDark, BrandImages.TrayLight, BrandImages.TrayDark }
        .Select(Image).FirstOrDefault(i => i is { Type: "image/png" or "image/jpeg" } && i.Data.Length <= MaxDeviceLogo)?.Data;

    /// <summary>Symbol neben der Uhr (Base64).</summary>
    public string? Tray(bool dark) => Image(dark ? BrandImages.TrayDark : BrandImages.TrayLight) is { } image ? Convert.ToBase64String(image.Data) : null;

    // ---- Adressen ohne Anmeldung ----

    public static void Map(WebApplication app)
    {
        app.MapGet("/branding/{kind}", (string kind, string? v, BrandSettings brand, HttpContext context) =>
        {
            if (brand.Image(kind) is not { } image) return Results.NotFound();
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            // Direkt geöffnet darf ein SVG nichts ausführen und nichts nachladen.
            headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";
            headers.CacheControl = v == image.Hash ? "public, max-age=31536000, immutable" : "no-cache";
            return Results.Bytes(image.Data, image.Type);
        }).AllowAnonymous();
        app.MapGet("/manifest.webmanifest", (BrandSettings brand, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Text(brand.Manifest(), "application/manifest+json");
        }).AllowAnonymous();
    }

    /// <summary>Für das Installieren als App.</summary>
    internal string Manifest()
    {
        List<object> icons = [];
        foreach (var kind in new[] { BrandImages.LogoDark, BrandImages.LogoLight })
            if (icons.Count == 0 && Image(kind) is { } own)
                icons.Add(new { src = Url(kind), sizes = BrandImages.SizeOf(own.Data) is { } size ? $"{size.Width}x{size.Height}" : "any", type = own.Type });
        if (icons.Count == 0)
            icons.AddRange([new { src = "/img/icon-192.png", sizes = "192x192", type = "image/png" }, new { src = "/img/icon-512.png", sizes = "512x512", type = "image/png" },
                new { src = "/img/icon-maskable-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" }, new { src = DefaultLogo, sizes = "any", type = "image/svg+xml" }]);
        return JsonSerializer.Serialize(new
        {
            name = Name, short_name = Texts.Name.Length > 0 ? Name : "Bastion", description = Languages.Texts.Say("Fernwartung und Geräteverwaltung"), id = "/", start_url = "/", scope = "/", display = "standalone",
            background_color = BrandColors.DarkSurface(Texts.BackDark)?.App ?? "#0f1418", theme_color = ThemeColor, lang = Languages.Texts.Current.Language.Code, icons,
        }, JsonSerializerOptions.Web);
    }

    public string ThemeColor => Texts.Color is { Length: > 0 } color ? BrandColors.Light(color).Base : "#0d9488";
}
