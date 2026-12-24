using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Verknüpfungen zu Webseiten beim Kunden (ab 0.44.0) und am Gerät (ab 0.70.2): Prüfen, Speichern, Löschen. Die Ansicht ist _Links.cshtml.</summary>
public static class WebLinks
{
    /// <summary>Was die Ansicht braucht. <paramref name="Id"/> ist der Kunde oder das Gerät der Seite.</summary>
    public sealed record View(Guid Id, IReadOnlyList<ILinkEntity> Links, bool CanEdit, string Empty);
    /// <param name="Error">Meldung für den Benutzer, wenn nichts gespeichert wurde.</param>
    /// <param name="Link">Null ohne Fehler = die Verknüpfung gibt es nicht (mehr).</param>
    public sealed record Saved(ILinkEntity? Link, string? Error = null);

    /// <summary>Nur http und https; ohne Schema gilt https. Null = ungültig.</summary>
    internal static string? NormalizeUrl(string? input)
    {
        var text = Validation.Clean(input, 2000);
        if (text.Length == 0) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0 && uri.AbsoluteUri.Length <= 2000 ? uri.AbsoluteUri : null;
    }

    /// <param name="own">Die Verknüpfungen dieses Kunden oder Geräts; andere lassen sich so nicht ändern.</param>
    /// <param name="create">Legt eine neue an, schon mit ihrem Besitzer.</param>
    public static async Task<Saved> SaveAsync<T>(BastionDbContext db, IQueryable<T> own, Func<T> create, Guid? linkId, string? title, string? url, string? description, CancellationToken ct)
        where T : class, ILinkEntity
    {
        if (NormalizeUrl(url) is not { } target) return new(null, "Die Adresse ist ungültig. Erlaubt sind http- und https-Adressen.");
        T? link;
        if (linkId is { } id)
        {
            link = await own.FirstOrDefaultAsync(l => l.Id == id, ct);
            if (link is null) return new(null);
        }
        else
        {
            link = create();
            (link.Id, link.CreatedUtc) = (Guid.CreateVersion7(), DateTimeOffset.UtcNow);
            db.Add(link);
        }
        var name = Validation.Clean(title, 200);
        link.Title = name.Length > 0 ? name : new Uri(target).Host;
        link.Url = target;
        link.Description = Validation.Clean(description, 500);
        await db.SaveChangesAsync(ct);
        return new(link);
    }

    /// <summary>Null = es gab sie nicht.</summary>
    public static async Task<ILinkEntity?> DeleteAsync<T>(BastionDbContext db, IQueryable<T> own, Guid linkId, CancellationToken ct) where T : class, ILinkEntity
    {
        var link = await own.FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return null;
        db.Remove(link);
        await db.SaveChangesAsync(ct);
        return link;
    }
}
