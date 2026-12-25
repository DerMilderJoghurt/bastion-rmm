using System.Text.Json;

namespace Bastion.Server.Customers;

/// <summary>Firmendaten eines Kunden (ab 0.40.0): Firmierung, abweichende Anschrift fürs Impressum, Register und Steuern, Kontakt.</summary>
public sealed record CompanyData
{
    public string LegalName { get; init; } = "";
    public string LegalForm { get; init; } = "";
    public string ImprintStreet { get; init; } = "";
    public string ImprintZip { get; init; } = "";
    public string ImprintCity { get; init; } = "";
    public string ImprintCountry { get; init; } = "";
    public string RegisterCourt { get; init; } = "";
    public string RegisterNumber { get; init; } = "";
    public string VatId { get; init; } = "";
    public string TaxNumber { get; init; } = "";
    public string Managers { get; init; } = "";
    public string ImprintEmail { get; init; } = "";
    public string ImprintPhone { get; init; } = "";
    public string ImprintWebsite { get; init; } = "";

    /// <summary>Grundfarbe für Berichte als #rrggbb, leer = Farbe der Instanz (ab 0.44.0).</summary>
    public string BrandColor { get; init; } = "";
    // Freitexte für Berichte (ab 0.44.0), Text als Markdown.
    public string Heading1 { get; init; } = "";
    public string Text1 { get; init; } = "";
    public string Heading2 { get; init; } = "";
    public string Text2 { get; init; } = "";
    public string Heading3 { get; init; } = "";
    public string Text3 { get; init; } = "";

    public const int MaxText = 10_000;

    internal static string CleanColor(string? value)
        => (value ?? "").Trim() is { Length: 7 } v && v[0] == '#' && v[1..].All(char.IsAsciiHexDigit) ? v.ToLowerInvariant() : "";

    public static CompanyData Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<CompanyData>(json, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>Alle Felder gekürzt und ohne Steuerzeichen.</summary>
    public CompanyData Clean() => new()
    {
        LegalName = Validation.Clean(LegalName, 200), LegalForm = Validation.Clean(LegalForm, 100),
        ImprintStreet = Validation.Clean(ImprintStreet, 200), ImprintZip = Validation.Clean(ImprintZip, 16),
        ImprintCity = Validation.Clean(ImprintCity, 100), ImprintCountry = Geo.GeoCountries.Clean(ImprintCountry),
        RegisterCourt = Validation.Clean(RegisterCourt, 200), RegisterNumber = Validation.Clean(RegisterNumber, 64),
        VatId = Validation.Clean(VatId, 32), TaxNumber = Validation.Clean(TaxNumber, 64), Managers = Validation.Clean(Managers, 500),
        ImprintEmail = Validation.Clean(ImprintEmail, 200), ImprintPhone = Validation.Clean(ImprintPhone, 64), ImprintWebsite = Validation.Clean(ImprintWebsite, 300),
        BrandColor = CleanColor(BrandColor),
        Heading1 = Validation.Clean(Heading1, 200), Text1 = Validation.Clean(Text1, MaxText),
        Heading2 = Validation.Clean(Heading2, 200), Text2 = Validation.Clean(Text2, MaxText),
        Heading3 = Validation.Clean(Heading3, 200), Text3 = Validation.Clean(Text3, MaxText),
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
}
