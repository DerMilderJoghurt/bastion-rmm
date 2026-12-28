using System.Globalization;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <summary>Eine Richtlinie, die ein Ordner an seinen Inhalt weitergibt.</summary>
/// <param name="Folder">Ordner, an dem sie verknüpft ist.</param>
public sealed record GpoLink(string Id, int Folder, bool Enforced);

/// <summary>Ein Schritt der Prüfung „Warum kommt sie nicht an?“.</summary>
/// <param name="Ok">null = nicht zu prüfen.</param>
public sealed record GpoStep(bool? Ok, string Title, string? Text = null);

/// <param name="Join">Kennung der Gruppe, in die das Objekt müsste.</param>
public sealed record GpoWhy(IReadOnlyList<GpoStep> Steps, string? Hint = null, string? Join = null, string? JoinName = null, string? ObjectId = null);

/// <summary>Rechnet aus dem gespeicherten Verzeichnis aus, wo welche Gruppenrichtlinie gilt (ab 0.103.0). Was am Gerät wirklich ankam, meldet das Gerät selbst.</summary>
public static class GpoLogic
{
    /// <summary>Alle, die sich angemeldet haben, und jeder.</summary>
    private const string Authenticated = "S-1-5-11", Everyone = "S-1-1-0", EnterpriseControllers = "S-1-5-9";

    /// <summary>Was für Objekte in diesem Ordner gilt: der eigene Ordner zuerst, dann nach oben. „Vererbung aus“ hält alles auf, was nicht erzwungen ist.</summary>
    public static List<GpoLink> In(AdTree tree, int folder)
    {
        var (found, blocked) = (new List<GpoLink>(), false);
        for (var f = folder; f >= 0; f = tree[f].Parent)
        {
            foreach (var l in tree[f].Links ?? []) if (l.Enabled && (!blocked || l.Enforced)) found.Add(new(l.Id, f, l.Enforced));
            blocked |= tree[f].Is(AdFlags.BlocksPolicies);
        }
        return found;
    }

    /// <summary>Was sich an den Gruppenrichtlinien ändert, wenn Objekte in einen anderen Ordner kommen.</summary>
    /// <param name="moved">Ordner nehmen ihre eigenen Verknüpfungen mit, deshalb zählt bei allen nur der Ordner darüber.</param>
    public static (List<string> Added, List<string> Dropped) Moved(AdTree tree, IEnumerable<int> moved, int target)
    {
        var after = In(tree, target).Select(l => l.Id).ToHashSet();
        var before = moved.Select(i => tree[i].Parent).Where(p => p >= 0).Distinct().SelectMany(p => In(tree, p)).Select(l => l.Id).ToHashSet();
        return ([.. after.Except(before)], [.. before.Except(after)]);
    }

    /// <summary>Betrifft der Computer- bzw. Benutzerteil dieses Objekt überhaupt?</summary>
    public static bool Active(AdPolicyDto p, bool user) => user ? p.UserOn && p.UserVersion > 0 : p.ComputerOn && p.ComputerVersion > 0;

    public static long Rid(string sid) => long.TryParse(sid[(sid.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static bool Matches(AdTree tree, int i, HashSet<int> groups, string sid)
    {
        var o = tree[i];
        if (sid is Authenticated or Everyone) return true;
        if (sid == EnterpriseControllers) return o.Is(AdFlags.Controller);
        var rid = Rid(sid);
        // Aus der Domäne zählt die Nummer am Ende, bei „Builtin“ ebenso.
        return (sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.StartsWith("S-1-5-32-", StringComparison.Ordinal)) && rid > 0 && (o.Rid == rid || groups.Any(g => tree[g].Rid == rid));
    }

    /// <summary>Darf das Objekt die Richtlinie übernehmen?</summary>
    public static bool Allowed(AdTree tree, int i, AdPolicyDto p, HashSet<int>? groups = null)
    {
        groups ??= tree.GroupsOf(i);
        return !p.For.Any(t => t.Deny && Matches(tree, i, groups, t.Sid)) && p.For.Any(t => !t.Deny && Matches(tree, i, groups, t.Sid));
    }

    public static bool ForAll(AdPolicyDto p) => p.For.Any(t => !t.Deny && t.Sid is Authenticated or Everyone) && !p.For.Any(t => t.Deny);

    /// <summary>Name des Grundes, den gpresult nennt, in einem Satz.</summary>
    /// <param name="names">Gruppen, für die sie gilt.</param>
    public static string? Reason(GpoStateDto s, AdPolicyDto? policy)
    {
        var only = policy?.For.Where(t => !t.Deny).Select(t => t.Name).ToList() ?? [];
        return s.Reason switch
        {
            GpoReasons.Security => (s.User is null, only.Count) switch
            {
                (true, 1) => $"Das Gerät ist nicht in der Gruppe {only[0]}",
                (false, 1) => $"Der Benutzer ist nicht in der Gruppe {only[0]}",
                (true, _) => "Das Gerät gehört zu keiner Gruppe, für die sie gilt",
                _ => "Der Benutzer gehört zu keiner Gruppe, für die sie gilt",
            },
            GpoReasons.Wmi => (s.Filter ?? policy?.Wmi) is { Length: > 0 } f ? $"Der WMI-Filter „{f}“ passt nicht" : "Der WMI-Filter passt nicht",
            GpoReasons.LinkOff => "Die Verknüpfung ist ausgeschaltet",
            GpoReasons.PartOff => s.User is null ? "Der Computerteil der Richtlinie ist ausgeschaltet" : "Der Benutzerteil der Richtlinie ist ausgeschaltet",
            GpoReasons.Empty => s.User is null ? "Für Computer steht nichts darin" : "Für Benutzer steht nichts darin",
            GpoReasons.Missing => "Das Gerät kann die Richtlinie nicht lesen: Dateien oder Rechte fehlen",
            GpoReasons.Blocked => "Der Ordner übernimmt nichts von oben",
            _ => s.State == GpoStates.Failed ? s.Error is { Length: > 0 } e ? $"Beim Anwenden kam ein Fehler: {e}" : "Beim Anwenden kam ein Fehler" : null,
        };
    }

    /// <summary>Prüft der Reihe nach, was dafür stimmen muss, dass eine Richtlinie ankommt.</summary>
    /// <param name="i">Computer oder Benutzer im Verzeichnis, -1 = nicht gefunden.</param>
    /// <param name="found">Meldung des Geräts dazu; null = gpresult nennt die Richtlinie gar nicht.</param>
    public static GpoWhy Why(AdTree tree, AdPolicyDto p, int i, bool user, GpoStateDto? found, GpoResultDto? result)
    {
        var steps = new List<GpoStep>();
        string? hint = null, join = null, joinName = null;
        var who = user ? "Der Benutzer" : "Das Gerät";
        if (i < 0) steps.Add(new(false, user ? "Der Benutzer ist nicht im Verzeichnis" : "Das Gerät ist nicht im Verzeichnis", "Bastion hat im gespeicherten Stand der Domäne kein Konto dazu gefunden."));
        else
        {
            var folder = tree[i].Parent;
            var here = In(tree, folder).Find(l => l.Id == p.Id);
            var names = p.Links.Select(l => l.Name).Distinct().ToList();
            var site = p.Links.FirstOrDefault(l => l.Site);
            if (here is not null) steps.Add(new(true, "Der Ordner stimmt", here.Folder == folder ? $"{who} liegt in „{tree[folder].Name}“, dort ist die Richtlinie verknüpft." : $"{who} liegt in „{tree[folder].Name}“, die Richtlinie kommt von „{tree[here.Folder].Name}“ darüber."));
            else if (site is not null) steps.Add(new(null, "Die Richtlinie hängt an einem Standort", $"Sie gilt für alle am Standort „{site.Name}“, egal in welchem Ordner."));
            else if (names.Count == 0) steps.Add(new(false, "Die Richtlinie ist nirgends verknüpft", "Ohne Verknüpfung mit einem Ordner wirkt sie nicht."));
            else
            {
                var above = tree.Above(i).ToHashSet();
                var on = p.Links.Where(l => above.Contains(tree.FindFolder(DistinguishedName.Path(l.Path)))).ToList();
                steps.Add(on.Count == 0 ? new(false, "Der Ordner stimmt nicht", names.Count == 1 ? $"{who} liegt in „{tree[folder].Name}“, verknüpft ist die Richtlinie mit „{names[0]}“." : $"{who} liegt in „{tree[folder].Name}“, die Richtlinie ist mit anderen Ordnern verknüpft.")
                    : on.All(l => !l.Enabled) ? new(true, "Der Ordner stimmt", $"{who} liegt in „{tree[folder].Name}“.")
                    : new(false, "Ein Ordner dazwischen übernimmt nichts von oben", $"Die Vererbung ist an „{Blocker(tree, i)}“ ausgeschaltet. Hilft: die Verknüpfung erzwingen oder die Vererbung wieder einschalten."));
                if (on.Count > 0 && on.All(l => !l.Enabled)) steps.Add(new(false, "Die Verknüpfung ist ausgeschaltet", "Einschalten geht in der Gruppenrichtlinienverwaltung: Rechtsklick auf die Verknüpfung."));
            }
        }

        var part = user ? p.UserOn : p.ComputerOn;
        var version = user ? p.UserVersion : p.ComputerVersion;
        if (!part) steps.Add(new(false, user ? "Der Benutzerteil ist ausgeschaltet" : "Der Computerteil ist ausgeschaltet", "Das steht in der Gruppenrichtlinienverwaltung unter „Details“ als Status der Richtlinie."));
        else if (version == 0) steps.Add(new(false, user ? "Für Benutzer steht nichts darin" : "Für Computer steht nichts darin", (user ? p.ComputerVersion : p.UserVersion) > 0 ? user ? "Die Richtlinie enthält nur Einstellungen für Computer." : "Die Richtlinie enthält nur Einstellungen für Benutzer." : "Die Richtlinie ist noch leer."));
        else if (steps.TrueForAll(s => s.Title != "Die Verknüpfung ist ausgeschaltet")) steps.Add(new(true, "Verknüpfung und Richtlinie sind an"));

        if (i >= 0)
        {
            var groups = tree.GroupsOf(i);
            var allow = p.For.Where(t => !t.Deny).ToList();
            var denied = p.For.FirstOrDefault(t => t.Deny && Matches(tree, i, groups, t.Sid));
            if (denied is not null) steps.Add(new(false, $"Für {denied.Name} ist sie ausdrücklich verboten", $"{who} gehört dazu. Ein Verbot geht immer vor."));
            else if (ForAll(p)) steps.Add(new(true, "Sie gilt für alle"));
            else if (allow.Count == 0) steps.Add(new(false, "Sie gilt für niemanden", "Trage in der Gruppenrichtlinienverwaltung unter „Sicherheitsfilterung“ ein, für wen sie gelten soll."));
            else if (Allowed(tree, i, p, groups))
            {
                var via = allow.FirstOrDefault(t => Matches(tree, i, groups, t.Sid))!;
                // Computer erfahren von neuen Gruppen erst beim Hochfahren: Im Verzeichnis stimmt es dann schon, am Gerät noch nicht.
                if (!user && found?.Reason == GpoReasons.Security && result?.Groups is { Count: > 0 } known && !known.Contains(via.Sid))
                {
                    steps.Add(new(false, "Das Gerät weiß noch nichts von seiner Gruppe", $"Es ist inzwischen in {via.Name}, das wirkt bei Computern aber erst nach einem Neustart."));
                    hint = "Starte das Gerät neu, danach kommt die Richtlinie an.";
                }
                else if (user && found?.Reason == GpoReasons.Security)
                {
                    steps.Add(new(false, "Der Benutzer weiß noch nichts von seiner Gruppe", $"Er ist inzwischen in {via.Name}, das wirkt erst nach dem nächsten Abmelden und Anmelden."));
                    hint = "Der Benutzer muss sich einmal ab- und wieder anmelden.";
                }
                else steps.Add(new(true, "Die Gruppe stimmt", $"Die Richtlinie gilt für {via.Name}."));
            }
            else
            {
                var only = string.Join(", ", allow.Take(5).Select(t => t.Name)) + (allow.Count > 5 ? " …" : "");
                steps.Add(new(false, user ? "Der Benutzer ist nicht in der Gruppe" : "Das Gerät ist nicht in der Gruppe", $"Die Richtlinie gilt nur für {only}."));
                var group = allow.Select(t => Enumerable.Range(0, tree.Items.Count).FirstOrDefault(x => tree[x].Kind == AdObjectKinds.Group && tree[x].Rid == Rid(t.Sid) && t.Sid.StartsWith("S-1-5-21-", StringComparison.Ordinal))).FirstOrDefault(x => x > 0);
                if (group > 0) (join, joinName) = (tree[group].Id, tree[group].Name);
                hint = user ? "Eine neue Gruppe wirkt bei Benutzern erst nach dem nächsten Anmelden." : "Eine neue Gruppe wirkt bei Computern erst nach einem Neustart.";
            }
        }
        if (!p.Reads) steps.Add(new(false, "Computer dürfen die Richtlinie nicht lesen", "Seit einem Update von 2016 (MS16-072) holt immer der Computer die Richtlinie, auch für Benutzer. Gib in der Gruppenrichtlinienverwaltung unter „Delegierung“ den „Domänencomputern“ das Recht „Lesen“."));

        if (p.Wmi is not { Length: > 0 } wmi) steps.Add(new(true, "Kein WMI-Filter"));
        else if (found?.Reason == GpoReasons.Wmi) steps.Add(new(false, "Der WMI-Filter passt nicht", $"„{wmi}“ schließt dieses Gerät aus" + (p.WmiQuery is { Length: > 0 } q ? $": {q}" : ".")));
        else steps.Add(new(found?.State == GpoStates.Applied ? true : null, $"WMI-Filter „{wmi}“", p.WmiQuery));

        if (result?.Server is { Length: > 0 } dc)
        {
            var behind = p.Behind?.FirstOrDefault(b => b.Split('.')[0].Equals(dc.Split('.')[0], StringComparison.OrdinalIgnoreCase));
            steps.Add(behind is null ? new(true, $"Das Gerät erreicht {Host(dc)}") : new(false, $"{Host(dc)} hat einen alten Stand", "Das Gerät holt sich die Richtlinien dort. Prüfe die Replikation von SYSVOL zwischen den Domänencontrollern."));
        }
        else if (result?.Problem is { } problem) steps.Add(new(false, "Das Gerät konnte nicht antworten", problem));
        if (found is { State: GpoStates.Failed }) steps.Add(new(false, "Beim Anwenden kam ein Fehler", found.Error));
        else if (found is { State: GpoStates.Applied }) steps.Add(new(true, "Die Richtlinie ist angekommen"));
        else if (found is null && result is not null && steps.TrueForAll(s => s.Ok != false))
        {
            steps.Add(new(null, "Das Gerät hat sie noch nicht geholt", "Im Verzeichnis passt alles. Computer holen Richtlinien alle 90 bis 120 Minuten."));
            hint = "Mit „Richtlinien neu laden“ geht es sofort.";
        }
        return new(steps, hint, join, joinName, i >= 0 ? tree[i].Id : null);
    }

    private static string Blocker(AdTree tree, int i) => tree[tree.Above(i).FirstOrDefault(f => tree[f].Is(AdFlags.BlocksPolicies))].Name;
    private static string Host(string name) => name.Split('.')[0].ToUpperInvariant();
}
