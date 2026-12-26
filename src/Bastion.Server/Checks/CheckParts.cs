namespace Bastion.Server.Checks;

/// <summary>
/// Einzelheiten einer Messung als Liste (ab 0.92.0), zum Beispiel jedes Bauteil eines Servers mit eigenem Zustand. Ein Sensor schreibt dafür in die erste Zeile
/// <see cref="Start"/> und in die letzte <see cref="End"/>, dazwischen Überschriften mit # und je Eintrag eine Zeile mit Tabulatoren:
/// Zustand (ok, warn, bad, skip, info), Name, Wert, was nicht stimmt, was sonst dazugehört. Alles andere zeigt Bastion wie bisher als Text.
/// </summary>
public static class CheckParts
{
    public const string Start = "[Liste]", End = "[Ende]";
    private const int MaxRows = 1000;

    /// <param name="Label">Name des Bauteils. Die Namen hier stehen absichtlich nicht unter denen, die <see cref="Languages.Texts"/> als Daten auslässt.</param>
    /// <param name="Text">Messwert.</param>
    /// <param name="State">Was nicht stimmt.</param>
    /// <param name="Hint">Was sonst dazugehört, etwa Modell und Seriennummer.</param>
    public sealed record Row(string Status, string Label, string? Text, string? State, string? Hint);
    public sealed record Group(string Title, List<Row> Rows);
    /// <param name="Cut">Unterwegs gekürzt, das Ende fehlt.</param>
    public sealed record Parts(List<Group> Groups, int Total, bool Cut);

    /// <summary>null = das ist keine Liste.</summary>
    public static Parts? Read(string? detail)
    {
        if (detail is null || detail.Split('\n') is not [Start, _, ..] lines) return null;
        var whole = lines[^1] == End;
        List<Group> groups = [];
        var total = 0;
        // Die letzte Zeile ist das Ende oder vielleicht nur zur Hälfte da.
        foreach (var line in lines.Skip(1).SkipLast(1).Take(MaxRows))
        {
            if (line.StartsWith('#')) { groups.Add(new(line[1..], [])); continue; }
            var cells = line.Split('\t');
            // Das Zertifikat steht als Text da, siehe CardCertificate.
            if (cells is [var text] && text.Split(": ", 2) is [var name, var value]) cells = ["info", name, value];
            if (cells.Length < 2 || cells[0] is not ("ok" or "warn" or "bad" or "skip" or "info")) continue;
            if (groups.Count == 0) groups.Add(new("", []));
            string? Cell(int i) => cells.Length > i && cells[i].Length > 0 ? cells[i] : null;
            groups[^1].Rows.Add(new(cells[0], cells[1], Cell(2), Cell(3), Cell(4)));
            total++;
        }
        // Was vor der ersten Überschrift steht, gehört zu ihr.
        if (groups is [{ Title: "" } loose, var first, ..]) { first.Rows.AddRange(loose.Rows); groups.RemoveAt(0); }
        groups.RemoveAll(g => g.Rows.Count == 0);
        return new(groups, total, !whole);
    }
}
