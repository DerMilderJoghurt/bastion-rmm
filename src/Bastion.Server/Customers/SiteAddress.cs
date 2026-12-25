using Bastion.Server.Data;
using Bastion.Server.Geo;

namespace Bastion.Server.Customers;

/// <summary>Anschrift und Kontakt eines Standorts aus einem Formular (ab 0.76.0).</summary>
public sealed class SiteInput
{
    public string? Street { get; set; }
    public string? AddressExtra { get; set; }
    public string? Zip { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }

    public static SiteInput Of(SiteEntity s) => new() { Street = s.Street, AddressExtra = s.AddressExtra, Zip = s.Zip, City = s.City, Country = s.Country, Phone = s.Phone, Email = s.Email };

    /// <summary>Übernimmt die Angaben. Rückgabe ist ein Fehler, dann bleibt alles beim Alten.</summary>
    public string? Apply(SiteEntity site)
    {
        var email = Validation.Clean(Email, 200);
        if (email.Length > 0 && !email.Contains('@')) return "Die E-Mail-Adresse ist ungültig.";
        site.Street = Validation.Clean(Street, 500);
        site.AddressExtra = Validation.Clean(AddressExtra, 200);
        site.Zip = Validation.Clean(Zip, 16);
        site.City = Validation.Clean(City, 100);
        site.Country = GeoCountries.Clean(Country);
        site.Phone = Validation.Clean(Phone, 64);
        site.Email = email;
        site.Address = Line(site);
        return null;
    }

    /// <summary>Alles in einer Zeile: „Musterweg 1, Haus B, 1010 Wien, Österreich“. Deutschland steht nicht dabei, ein Land ohne Anschrift auch nicht.</summary>
    public static string Line(SiteEntity s)
    {
        var line = string.Join(", ", new[] { s.Street, s.AddressExtra, $"{s.Zip} {s.City}" }.Select(p => p.Trim()).Where(p => p.Length > 0));
        return line.Length == 0 || s.Country.Length == 0 || s.Country == GeoCountries.Default ? line : $"{line}, {s.Country}";
    }
}
