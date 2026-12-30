using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Sharing;

namespace Bastion.Server.Community;

/// <summary>Eine Zeile im Verlauf eines Wunsches: eine Antwort oder eine Änderung des Stands.</summary>
/// <param name="State">Leer = Antwort, sonst der neue Stand.</param>
/// <param name="Team">Geschrieben von denen, die die Community betreiben.</param>
public sealed record TalkLine(long Id, [property: AsIs] string Author, long AuthorId, [property: AsIs] string Text, DateTimeOffset At, bool Team, string State = "");

/// <summary>Was auf GitHub unter einem Wunsch oder Fehler steht. Alles darin hat jemand Fremdes geschrieben, es ist nur Text.</summary>
public sealed partial record CommunityTalk(int Issue, string Kind, [property: AsIs] string Title, [property: AsIs] string Text, string State, [property: AsIs] string Author, long AuthorId, DateTimeOffset Created, List<TalkLine> Lines)
{
    public const string Open = "open", Planned = "planned", Done = "done", Refused = "refused", Closed = "closed";
    /// <summary>Etiketten setzt die Verwaltung einzeln. Was so dicht aufeinander folgt, ist eine Änderung.</summary>
    private static readonly TimeSpan Together = TimeSpan.FromSeconds(90);
    private const int MaxLines = 300, MaxText = 8000;

    [GeneratedRegex(@"^\[(Wunsch|Fehler)\]\s*")] private static partial Regex Lead();
    [GeneratedRegex(@"^<!--.*?-->\n?")] private static partial Regex Mark();
    [GeneratedRegex(@"\n+---\nBastion [^\n]*$")] private static partial Regex Foot();

    public int Answers => Lines.Count(l => l.State.Length == 0);

    /// <summary>Was der Benutzer noch nicht gesehen hat. Eigenes zählt nicht.</summary>
    public int Unread(DateTimeOffset? read, long me) => Lines.Count(l => l.AuthorId != me && (read is null || l.At > read));

    public static CommunityTalk Read(JsonElement issue, IEnumerable<JsonElement> events, string owner)
    {
        var (author, authorId) = Who(issue, "user");
        var raw = Str(issue, "title");
        var body = Foot().Replace(Mark().Replace(Str(issue, "body").Replace("\r\n", "\n", StringComparison.Ordinal), ""), "");
        List<TalkLine> lines = [];
        HashSet<string> labels = new(StringComparer.OrdinalIgnoreCase);
        var closed = false;
        var state = Open;
        foreach (var e in events.Where(e => e.ValueKind == JsonValueKind.Object).Select(e => (E: e, At: At(e))).Where(e => e.At is not null).OrderBy(e => e.At))
        {
            var (name, at) = (Str(e.E, "event"), e.At!.Value);
            if (name == "commented")
            {
                var (who, id) = Who(e.E, "user");
                var text = Str(e.E, "body");
                // Was sich der Abgleich oder die Verwaltung merkt, geht niemanden etwas an.
                if (Bot(e.E, "user") || text.TrimStart().StartsWith("<!-- bastion:", StringComparison.Ordinal)) continue;
                text = ShareEntry.Block(text, MaxText);
                if (text.Length > 0) lines.Add(new(e.E.TryGetProperty("id", out var n) && n.TryGetInt64(out var number) ? number : 0, who, id, text, at, Team(e.E, who, owner)));
                continue;
            }
            switch (name)
            {
                case "labeled": labels.Add(Label(e.E)); break;
                case "unlabeled": labels.Remove(Label(e.E)); break;
                case "closed": closed = true; break;
                case "reopened": closed = false; break;
                default: continue;
            }
            var now = StateOf(labels, closed);
            if (now == state) continue;
            var (by, byId) = Who(e.E, "actor");
            if (lines is [.., { State.Length: > 0 } last] && at - last.At < Together)
            {
                lines.RemoveAt(lines.Count - 1);
                if (now == (lines.FindLast(l => l.State.Length > 0)?.State ?? Open)) { state = now; continue; }
            }
            lines.Add(new(0, by, byId, "", at, string.Equals(by, owner, StringComparison.OrdinalIgnoreCase), state = now));
        }
        // Der Verlauf kann gekürzt sein. Es gilt, was am Eintrag selbst steht.
        HashSet<string> final = new(StringComparer.OrdinalIgnoreCase);
        if (issue.TryGetProperty("labels", out var list) && list.ValueKind == JsonValueKind.Array) foreach (var l in list.EnumerateArray()) final.Add(Str(l, "name"));
        state = StateOf(final, Str(issue, "state") == "closed");
        var bug = final.Contains("Fehler") || !final.Contains("Wunsch") && raw.StartsWith("[Fehler]", StringComparison.Ordinal);
        return new(issue.GetProperty("number").GetInt32(), bug ? CommunityWish.Bug : CommunityWish.Wish, ShareEntry.Line(Lead().Replace(raw, ""), 200), ShareEntry.Block(body, 4000), state, author, authorId,
            At(issue) ?? DateTimeOffset.UnixEpoch, lines.Count > MaxLines ? lines[^MaxLines..] : lines);
    }

    private static string StateOf(HashSet<string> labels, bool closed)
        => labels.Contains("abgelehnt") || labels.Contains("gesperrt") ? Refused : labels.Contains("fertig") ? Done : closed ? Closed : labels.Contains("geplant") ? Planned : Open;

    private static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static string Label(JsonElement e) => e.TryGetProperty("label", out var l) ? Str(l, "name") : "";
    private static DateTimeOffset? At(JsonElement e) => DateTimeOffset.TryParse(Str(e, "created_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) ? at : null;
    private static (string Name, long Id) Who(JsonElement e, string name)
        => e.TryGetProperty(name, out var u) && u.ValueKind == JsonValueKind.Object ? (ShareEntry.Line(Str(u, "login"), 60), u.TryGetProperty("id", out var id) && id.TryGetInt64(out var n) ? n : 0) : ("", 0);
    private static bool Bot(JsonElement e, string name) => e.TryGetProperty(name, out var u) && (Str(u, "type") == "Bot" || Str(u, "login").EndsWith("[bot]", StringComparison.Ordinal));
    private static bool Team(JsonElement e, string who, string owner) => string.Equals(who, owner, StringComparison.OrdinalIgnoreCase) || Str(e, "author_association") is "OWNER" or "MEMBER" or "COLLABORATOR";
}
