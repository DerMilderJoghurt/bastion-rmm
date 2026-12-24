namespace Bastion.Server.Customers;

/// <summary>Tags eines Kunden oder Standorts mit dem Schalter „Vererben“ je Tag (ab 0.70.2).</summary>
/// <param name="Passing">Die eigenen Tags, die nach unten vererben.</param>
/// <param name="Below">Wer erbt, für den Hinweis am Schalter.</param>
/// <param name="Links">Die Herkunft geerbter Tags verlinken.</param>
public sealed record TagBox(string Url, IReadOnlyList<string> Own, IReadOnlyList<string> Passing, IReadOnlyList<InheritedTag> Inherited, IReadOnlyList<string> Known, bool CanEdit, string Hint, string Below, bool Links)
{
    /// <summary>Prüft die Angaben aus dem Browser. Vererben kann nur, was auch da ist.</summary>
    public static (string[] Tags, string[] Passing) Parse(string? tags, string? inherited)
    {
        var own = Pages.Customers.DetailsModel.ParseTags(tags);
        var passing = Pages.Customers.DetailsModel.ParseTags(inherited);
        return (own, [.. own.Where(t => passing.Contains(t, StringComparer.OrdinalIgnoreCase))]);
    }

    /// <summary>Für den Activity Feed: alle Tags, vererbte gekennzeichnet.</summary>
    public static string Describe(IReadOnlyList<string> tags, IReadOnlyList<string> passing)
        => "Tags: " + (tags.Count == 0 ? "–" : string.Join(", ", tags.Select(t => passing.Contains(t, StringComparer.OrdinalIgnoreCase) ? $"{t} (vererbt)" : t)));
}
