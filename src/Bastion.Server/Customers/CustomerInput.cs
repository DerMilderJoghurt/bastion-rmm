using Bastion.Server.Data;
using Bastion.Server.Geo;

namespace Bastion.Server.Customers;

/// <summary>Stammdaten, Kontakt und Anschrift eines Kunden aus einem Formular, beim Anlegen und beim Bearbeiten.</summary>
public class CustomerInput
{
    public string? Name { get; set; }
    public string? Number { get; set; }
    public string? Matchcode { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Website { get; set; }
    public string? Street { get; set; }
    public string? Zip { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }

    /// <summary>Übernimmt die Angaben. Rückgabe ist ein Fehler, dann bleibt alles beim Alten.</summary>
    public string? Apply(CustomerEntity customer)
    {
        var name = Validation.Clean(Name, 200);
        if (name.Length == 0) return "Bitte einen Namen angeben.";
        var email = Validation.Clean(Email, 200);
        if (email.Length > 0 && !email.Contains('@')) return "Die E-Mail-Adresse ist ungültig.";
        customer.Name = name;
        customer.Number = Validation.Clean(Number, 32);
        customer.Matchcode = Validation.Clean(Matchcode, 64);
        customer.Email = email;
        customer.Phone = Validation.Clean(Phone, 64);
        customer.Website = Validation.Clean(Website, 300);
        customer.Street = Validation.Clean(Street, 200);
        customer.Zip = Validation.Clean(Zip, 16);
        customer.City = Validation.Clean(City, 100);
        customer.Country = GeoCountries.Clean(Country);
        return null;
    }

    /// <summary>Anschrift und Kontakt als Vorschlag für den ersten Standort.</summary>
    public static SiteInput ForFirstSite(CustomerEntity c) => new() { Street = c.Street, Zip = c.Zip, City = c.City, Country = c.Country, Phone = c.Phone, Email = c.Email };
}
