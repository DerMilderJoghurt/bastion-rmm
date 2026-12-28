using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <param name="Places">Namen der Orte, an denen sie verknüpft ist.</param>
/// <param name="Ok">So viele Geräte bzw. Benutzer haben sie übernommen, von <paramref name="Of"/>.</param>
/// <param name="Users">Gezählt sind Benutzer, weil für Computer nichts darin steht.</param>
/// <param name="Reached">Fertiger Satz dazu.</param>
public sealed record GpoRow(string Id, string Name, [property: AsIs] IReadOnlyList<string> Places, int Ok, int Of, bool Users, string Reached, IReadOnlyList<AdMark> Marks, DateTimeOffset? Changed, int Version);

/// <summary>Eine Richtlinie an einem Computer oder bei einem Benutzer.</summary>
/// <param name="ObjectId">Konto im Verzeichnis.</param>
/// <param name="Known">Das Gerät hat etwas dazu gemeldet, „Warum?“ geht also.</param>
public sealed record GpoTarget(string? ObjectId, string Name, [property: AsIs] string? Sub, string Kind, AdLink? Device, string State, string Text, string Tone, string? Why, DateTimeOffset? At, bool Known);

/// <summary>Setzt zusammen, was die Domäne vorgibt und was die Geräte gemeldet haben (ab 0.103.0).</summary>
public sealed class AdPolicies(AdTree tree, AdPoliciesDto policies, IReadOnlyDictionary<string, AdDevice> devices, IReadOnlyDictionary<Guid, GpoResultDto> results)
{
    private sealed record Seen(int Index, AdDevice? Device, GpoResultDto? Result, HashSet<string> Here);
    private sealed record SeenUser(int Index, Dictionary<string, (AdDevice Device, GpoResultDto Result, GpoStateDto State)> States, HashSet<string> Here, AdDevice Device, GpoResultDto Result);
    private readonly Dictionary<int, HashSet<string>> _folders = [];
    private List<Seen>? _computers;
    private List<SeenUser>? _users;

    private HashSet<string> Here(int i)
    {
        var folder = tree[i].Parent;
        return _folders.TryGetValue(folder, out var known) ? known : _folders[folder] = [.. GpoLogic.In(tree, folder).Select(l => l.Id)];
    }

    private List<Seen> Computers => _computers ??= [.. Enumerable.Range(0, tree.Items.Count).Where(i => tree[i].Kind == AdObjectKinds.Computer && !tree[i].Is(AdFlags.Disabled)).Select(i =>
    {
        var device = devices.GetValueOrDefault(tree.SamOf(i).TrimEnd('$'));
        return new Seen(i, device, device is null ? null : results.GetValueOrDefault(device.Id), Here(i));
    })];

    private List<SeenUser> Users
    {
        get
        {
            if (_users is not null) return _users;
            var found = new Dictionary<int, SeenUser>();
            // Zuerst die Geräte, die sich zuletzt gemeldet haben: Ihr Stand gilt.
            foreach (var c in Computers.Where(c => c.Result is not null).OrderByDescending(c => c.Result!.At))
                foreach (var s in c.Result!.Items.Where(s => s.User is not null))
                {
                    var i = tree.FindSam(s.User);
                    if (i < 0 || tree[i].Kind != AdObjectKinds.User) continue;
                    if (!found.TryGetValue(i, out var user)) found[i] = user = new(i, [], Here(i), c.Device!, c.Result);
                    user.States.TryAdd(s.Id, (c.Device!, c.Result, s));
                }
            return _users = [.. found.Values];
        }
    }

    private static bool AtSite(AdPolicyDto p) => p.Links.Any(l => l.Site && l.Enabled);
    private static GpoStateDto? Mine(Seen c, string id) => c.Result?.Items.FirstOrDefault(s => s.Id == id && s.User is null);

    public GpoRow Row(AdPolicyDto p)
    {
        var (ok, of, users) = Reach(p);
        var marks = Marks(p);
        if (of > 0 && ok < of && marks.TrueForAll(m => m.Tone != "outline")) marks.Insert(0, new("missing", "Kommt nicht überall an", "warn"));
        var text = of == 0 ? "—" : (users, of) switch { (true, 1) => $"{ok} von 1 Benutzer", (true, _) => $"{ok} von {of} Benutzern", (_, 1) => $"{ok} von 1 Gerät", _ => $"{ok} von {of} Geräten" };
        return new(p.Id, p.Name, [.. p.Links.Select(l => l.Name).Distinct()], ok, of, users, text, marks, p.Changed, p.Version);
    }

    private (int Ok, int Of, bool Users) Reach(AdPolicyDto p)
    {
        if (GpoLogic.Active(p, false))
        {
            var (ok, of) = (0, 0);
            foreach (var c in Computers.Where(c => c.Result is not null && (c.Here.Contains(p.Id) || AtSite(p) && Mine(c, p.Id) is not null)))
            {
                var s = Mine(c, p.Id);
                // Ein WMI-Filter soll ja gerade manche Geräte auslassen.
                if (s?.State == GpoStates.Skipped) continue;
                of++;
                if (s?.State == GpoStates.Applied) ok++;
            }
            return (ok, of, false);
        }
        if (GpoLogic.Active(p, true))
        {
            var mine = Users.Where(u => u.Here.Contains(p.Id) && u.States.GetValueOrDefault(p.Id).State?.State != GpoStates.Skipped).ToList();
            return (mine.Count(u => u.States.GetValueOrDefault(p.Id).State?.State == GpoStates.Applied), mine.Count, true);
        }
        return (0, 0, false);
    }

    /// <summary>Was an der Richtlinie selbst auffällt.</summary>
    public static List<AdMark> Marks(AdPolicyDto p)
    {
        var marks = new List<AdMark>();
        if (p.Links.Count == 0) marks.Add(new("unlinked", "Ohne Wirkung", "outline"));
        else if (p.Links.All(l => !l.Enabled)) marks.Add(new("off", "Verknüpfung aus", "outline"));
        if (!p.ComputerOn && !p.UserOn) marks.Add(new("off", "Ausgeschaltet", "outline"));
        else if (p.Version == 0) marks.Add(new("empty", "Leer", "outline"));
        if (p.FilesVersion is null) marks.Add(new("files", "Dateien fehlen", "bad"));
        else if (p.FilesVersion != p.Version) marks.Add(new("files", "Dateien haben einen anderen Stand", "warn"));
        if (p.Behind is { Count: > 0 } behind) marks.Add(new("behind", behind.Count == 1 ? $"{AdViews.HostName(behind[0])} hat alten Stand" : $"{behind.Count} Server haben alten Stand", "warn"));
        if (!p.Reads) marks.Add(new("reads", "Computer dürfen sie nicht lesen", "warn"));
        return marks;
    }

    public static (string Text, string Tone) State(string? state) => state switch
    {
        GpoStates.Applied => ("Angekommen", "ok"), GpoStates.Failed => ("Mit Fehler", "bad"), GpoStates.Denied => ("Nicht angekommen", "bad"), GpoStates.Skipped => ("Passt nicht", "outline"), GpoStates.Off => ("Ausgeschaltet", "outline"), _ => ("Noch nicht geholt", "warn"),
    };

    /// <summary>Alle Computer und Benutzer, die eine Richtlinie betrifft.</summary>
    public List<GpoTarget> Targets(AdPolicyDto p)
    {
        var list = new List<GpoTarget>();
        if (GpoLogic.Active(p, false))
            foreach (var c in Computers)
            {
                var s = Mine(c, p.Id);
                if (!c.Here.Contains(p.Id) && s is null) continue;
                var o = tree[c.Index];
                var link = c.Device is { } d ? new AdLink(d.Id, d.Name, d.Online) : null;
                var (text, tone) = c.Result is null ? ("Nicht bekannt", "outline") : State(s?.State);
                var why = link is null ? "Auf diesem Computer fehlt der Agent" : c.Result is null ? "Das Gerät hat noch nichts dazu gemeldet" : s is null ? "Im Verzeichnis passt alles, das Gerät holt sie beim nächsten Mal" : GpoLogic.Reason(s, p);
                list.Add(new(o.Id, o.Name, null, AdObjectKinds.Computer, link, c.Result is null ? "unknown" : s?.State ?? "waiting", text, tone, why, c.Result?.At, c.Result is not null));
            }
        if (GpoLogic.Active(p, true))
            foreach (var u in Users)
            {
                var hit = u.States.TryGetValue(p.Id, out var known);
                if (!hit && !u.Here.Contains(p.Id)) continue;
                var (o, s, d) = (tree[u.Index], hit ? known.State : null, hit ? known.Device : u.Device);
                var (text, tone) = State(s?.State);
                list.Add(new(o.Id, o.Name, tree.SamOf(u.Index), AdObjectKinds.User, new(d.Id, d.Name, d.Online), s?.State ?? "waiting", text, tone, s is null ? "Im Verzeichnis passt alles, das Gerät holt sie beim nächsten Mal" : GpoLogic.Reason(s, p), (hit ? known.Result : u.Result).At, true));
            }
        return [.. list.OrderBy(t => t.Tone switch { "bad" => 0, "warn" => 1, "ok" => 2, _ => 3 }).ThenBy(t => t.Kind).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public IReadOnlyList<GpoRow> Rows() => [.. policies.Items.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(Row)];
}
