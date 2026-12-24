namespace Bastion.Server.Customers;

/// <summary>Tags eines Kunden oder Standorts (ab 0.70.2). Je Tag „Nur hier“, „Hier und vererben“ oder „Nur vererben“ (ab 0.71.0).</summary>
/// <param name="Passing">Tags, die nach unten vererben. Stehen sie nicht auch in Own, hat der Kunde oder Standort sie selbst nicht.</param>
/// <param name="Here">Um wen es geht, zum Beispiel „der Kunde“.</param>
/// <param name="Below">Wer erbt, für die Hinweise.</param>
/// <param name="Links">Die Herkunft geerbter Tags verlinken.</param>
public sealed record TagBox(string Url, IReadOnlyList<string> Own, IReadOnlyList<string> Passing, IReadOnlyList<InheritedTag> Inherited, IReadOnlyList<string> Known, bool CanEdit, string Hint, string Here, string Below, bool Links)
{
    /// <summary>Prüft die Angaben aus dem Browser. Vererbtes übernimmt die Schreibweise des eigenen Tags.</summary>
    public static (string[] Tags, string[] Passing) Parse(string? tags, string? inherited)
    {
        var own = Pages.Customers.DetailsModel.ParseTags(tags);
        var passing = Pages.Customers.DetailsModel.ParseTags(inherited);
        return (own, Match(own, passing));
    }

    /// <summary>Vererbte Tags in der Schreibweise und Reihenfolge der eigenen, dahinter die nur vererbten.</summary>
    public static string[] Match(IReadOnlyCollection<string> own, IReadOnlyCollection<string> passing)
        => [.. own.Where(t => passing.Contains(t, StringComparer.OrdinalIgnoreCase)), .. passing.Where(t => !own.Contains(t, StringComparer.OrdinalIgnoreCase))];

    /// <summary>Für den Activity Feed: alle Tags, vererbte gekennzeichnet.</summary>
    public static string Describe(IReadOnlyList<string> tags, IReadOnlyList<string> passing)
        => "Tags: " + (tags.Count + passing.Count == 0 ? "–" : string.Join(", ", tags.Select(t => passing.Contains(t, StringComparer.OrdinalIgnoreCase) ? $"{t} (vererbt)" : t)
            .Concat(passing.Where(t => !tags.Contains(t, StringComparer.OrdinalIgnoreCase)).Select(t => $"{t} (nur vererbt)"))));
}
