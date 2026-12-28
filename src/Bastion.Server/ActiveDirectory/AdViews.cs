using System.Globalization;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <param name="Key">Womit die Oberfläche filtert und einfärbt, z. B. locked.</param>
public sealed record AdMark(string Key, string Text, string Tone = "");
public sealed record AdLink(Guid Id, string Name, bool Online);

/// <summary>Eine Zeile in den Listen des Verzeichnisses.</summary>
/// <param name="Sub">Anmeldename, Mitgliederzahl oder Mailadresse.</param>
/// <param name="Note">Beschreibung aus dem Verzeichnis.</param>
/// <param name="PlaceId">Ordner, in dem es liegt.</param>
/// <param name="Below">Bei Ordnern: So viele Objekte liegen darin.</param>
/// <param name="Bitlocker">Zum Computer liegt ein BitLocker-Schlüssel im Verzeichnis.</param>
public sealed record AdRow(string Id, string Kind, string Name, [property: AsIs] string? Sub, string Type, IReadOnlyList<AdMark> Marks, [property: AsIs] string? Note, DateTimeOffset? Last, DateTimeOffset? Ends,
    [property: AsIs] string? Place, string? PlaceId, string? Os = null, AdLink? Device = null, int? Members = null, [property: AsIs] string? Sam = null, bool System = false, bool Admin = false, int Below = 0, bool Bitlocker = false);

/// <param name="Sort">Zum Sortieren von „Seit“, in Tagen.</param>
/// <param name="Do">Vorgeschlagener Knopf: unlock, password, disable oder delete.</param>
public sealed record AdAccountRow(AdRow Row, IReadOnlyList<AdMark> Why, string Since, double Sort, string Advice, AdLink? From = null, string? Do = null);

/// <param name="Go">Unterreiter, zu dem „Ansehen“ führt, z. B. acc:locked.</param>
/// <param name="Help">Anleitung in einzelnen Schritten.</param>
public sealed record AdIssue(string Tone, string Title, string Text, string? Go = null, IReadOnlyList<string>? Help = null)
{
    /// <summary>Listen von Texten übersetzt <see cref="Texts"/> nicht von selbst.</summary>
    public IReadOnlyList<string>? Help { get; init; } = Help is null ? null : [.. Help.Select(Texts.Say)];
}

public sealed record AdNode(string Id, string Kind, string Name, int Parent, int Count, bool Hidden, bool System, bool Blocks, IReadOnlyList<string>? Policies = null);

/// <summary>Bereitet den gespeicherten Stand einer Domäne für die Oberfläche auf (ab 0.103.0).</summary>
public static class AdViews
{
    /// <summary>So lange vorher gilt ein Kennwort als „läuft bald ab“.</summary>
    public const int SoonDays = 14;
    public const int StaleDays = 90;
    /// <summary>Mehr Zeilen zeigt eine Liste nicht auf einmal.</summary>
    public const int MaxRows = 5000;

    private static DateTimeOffset? Time(long seconds) => seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    public static int Days(long seconds, DateTimeOffset now) => (int)Math.Floor((now.ToUnixTimeSeconds() - seconds) / 86400.0);
    public static string DaysText(int days) => days switch { <= 0 => "Heute", 1 => "Gestern", < 730 => $"{days} Tage", _ => $"{days / 365} Jahre" };

    public static string Type(AdObjectDto o) => o.Kind != AdObjectKinds.Group ? o.Is(AdFlags.Controller) ? "Domänencontroller" : AdObjectKinds.Title(o.Kind) : o.Is(AdFlags.Distribution) ? "Verteilergruppe"
        : o.Scope switch { "local" => "Sicherheitsgruppe, lokal", "universal" => "Sicherheitsgruppe, universal", _ => "Sicherheitsgruppe, global" };

    /// <summary>Zustand eines Kontos, das Wichtigste zuerst.</summary>
    public static List<AdMark> Marks(AdObjectDto o, DateTimeOffset now)
    {
        var marks = new List<AdMark>();
        if (o.Kind is not (AdObjectKinds.User or AdObjectKinds.Computer or AdObjectKinds.Managed)) return marks;
        var t = now.ToUnixTimeSeconds();
        if (o.Is(AdFlags.Disabled)) marks.Add(new("off", "Deaktiviert", "outline"));
        if (o.Is(AdFlags.Locked)) marks.Add(new("locked", "Gesperrt", "bad"));
        if (!o.Is(AdFlags.Disabled) && o.Ends > 0 && o.Ends < t) marks.Add(new("ended", "Konto abgelaufen", "warn"));
        if (!o.Is(AdFlags.Disabled) && o.PasswordEnds > 0 && o.PasswordEnds < t) marks.Add(new("expired", "Kennwort abgelaufen", "warn"));
        else if (!o.Is(AdFlags.Disabled) && o.Is(AdFlags.MustChange)) marks.Add(new("must", "Muss Kennwort ändern", "info"));
        if (marks.Count == 0) marks.Add(new("ok", "Aktiv", "ok"));
        if (o.Is(AdFlags.Admin) && o.Kind != AdObjectKinds.Computer) marks.Add(new("admin", "Domänen-Admin", "info"));
        return marks;
    }

    public static AdLink? DeviceOf(AdTree tree, int i, IReadOnlyDictionary<string, AdDevice> devices)
        => tree[i].Kind == AdObjectKinds.Computer && devices.TryGetValue(tree.SamOf(i).TrimEnd('$'), out var d) ? new(d.Id, d.Name, d.Online) : null;

    public static AdRow Row(AdTree tree, int i, IReadOnlyDictionary<string, AdDevice> devices, DateTimeOffset now)
    {
        var o = tree[i];
        var folder = AdObjectKinds.Folder(o.Kind);
        var members = o.Kind == AdObjectKinds.Group ? tree.Members(i).Count : (int?)null;
        var sub = o.Kind switch { AdObjectKinds.User or AdObjectKinds.Managed => tree.SamOf(i), AdObjectKinds.Contact => o.Mail, AdObjectKinds.Group when o.Is(AdFlags.Distribution) => o.Mail, _ => null };
        return new(o.Id, o.Kind, o.Name, sub, Type(o), Marks(o, now), o.Text, Time(o.LastLogon), o.Is(AdFlags.Disabled) ? null : Time(o.PasswordEnds), o.Parent < 0 ? null : tree.Path(o.Parent), o.Parent < 0 ? null : tree[o.Parent].Id, o.Os,
            DeviceOf(tree, i, devices), members, tree.SamOf(i), o.Is(AdFlags.System), o.Is(AdFlags.Admin), folder ? tree.Below(i).Count() : 0, o.Is(AdFlags.BitLocker));
    }

    /// <summary>Ordner für den Baum. <paramref name="all"/> zeigt auch, was Microsoft nur in der erweiterten Ansicht zeigt.</summary>
    /// <param name="policies">Auch die verknüpften Gruppenrichtlinien nennen, dann nur Ordner mit Verknüpfungen samt ihren oberen Ordnern.</param>
    public static List<AdNode> Nodes(AdTree tree, bool all, bool policies = false)
    {
        var nodes = new List<AdNode>();
        var at = new Dictionary<int, int>();
        var linked = policies ? Enumerable.Range(0, tree.Items.Count).Where(i => tree[i].Links is { Count: > 0 }).SelectMany(i => tree.Above(i).Append(i)).Append(0).ToHashSet() : null;
        for (var i = 0; i < tree.Items.Count; i++)
        {
            var o = tree[i];
            if (!AdObjectKinds.Folder(o.Kind) || linked?.Contains(i) == false) continue;
            var parent = o.Parent < 0 ? -1 : at.GetValueOrDefault(o.Parent, -2);
            if (parent == -2 || !all && !policies && Hidden(tree, i)) continue;
            at[i] = nodes.Count;
            nodes.Add(new(o.Id, o.Kind, o.Name, parent, tree.Children(i).Count(c => !AdObjectKinds.Folder(tree[c].Kind)), o.Is(AdFlags.Hidden), o.Is(AdFlags.System), o.Is(AdFlags.BlocksPolicies), policies ? [.. (o.Links ?? []).Select(l => l.Id)] : null));
        }
        return nodes;
    }

    /// <summary>„ForeignSecurityPrincipals“ und „Managed Service Accounts“ zeigt auch Microsoft ohne erweiterte Ansicht.</summary>
    private static bool Hidden(AdTree tree, int i) => tree[i].Is(AdFlags.Hidden) && tree[i].Kind == AdObjectKinds.Container;

    /// <summary>Gespeicherte Abfragen über dem Baum.</summary>
    public static IEnumerable<int> Query(AdTree tree, string key, IReadOnlyDictionary<string, AdDevice> devices, DateTimeOffset now) => Enumerable.Range(0, tree.Items.Count).Where(i => key switch
    {
        "locked" => tree[i].Is(AdFlags.Locked),
        "soon" => Soon(tree[i], now),
        "noagent" => NoAgent(tree, i, devices, now),
        _ => false,
    });

    private static bool Soon(AdObjectDto o, DateTimeOffset now) => o.Kind == AdObjectKinds.User && !o.Is(AdFlags.Disabled) && o.PasswordEnds > now.ToUnixTimeSeconds() && o.PasswordEnds < now.AddDays(SoonDays).ToUnixTimeSeconds();
    /// <summary>Ein Windows-Computer, der noch benutzt wird und in Bastion fehlt. Uralte Konten zählen nicht: Dort fehlt kein Agent, sondern das Gerät.</summary>
    public static bool NoAgent(AdTree tree, int i, IReadOnlyDictionary<string, AdDevice> devices, DateTimeOffset now)
        => tree[i] is { Kind: AdObjectKinds.Computer } o && !o.Is(AdFlags.Disabled) && o.LastLogon > now.AddDays(-StaleDays).ToUnixTimeSeconds() && DeviceOf(tree, i, devices) is null;

    /// <summary>Suche nach Name, Anmeldename, Mail oder Beschreibung. Jedes Wort muss vorkommen.</summary>
    public static bool Matches(AdTree tree, int i, string[] words)
    {
        var o = tree[i];
        return words.All(w => Has(o.Name, w) || Has(o.Sam, w) || Has(o.Display, w) || Has(o.Upn, w) || Has(o.Mail, w) || Has(o.Text, w) || Has(o.Department, w));
        static bool Has(string? text, string word) => text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
    }
    public static string[] Words(string? q) => (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---- Konten prüfen ----
    public static List<AdAccountRow> Accounts(AdTree tree, AdBaseDto? domain, IReadOnlyDictionary<string, AdDevice> devices, int staleDays, DateTimeOffset now)
    {
        var rows = new List<(int Rank, AdAccountRow Row)>();
        var locks = (domain?.Locks ?? []).GroupBy(l => l.Sam, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.At).First(), StringComparer.OrdinalIgnoreCase);
        var t = now.ToUnixTimeSeconds();
        for (var i = 0; i < tree.Items.Count; i++)
        {
            var o = tree[i];
            if (o.Kind is not (AdObjectKinds.User or AdObjectKinds.Computer) || o.Rid is 501 or 502 && o.Is(AdFlags.Disabled) || o.Rid == 502) continue;
            var (why, since, sort, advice, rank, act) = (new List<AdMark>(), "—", 0.0, "", 9, (string?)null);
            AdLink? from = null;
            void Add(int r, AdMark mark, string s, double days, string a, string? button)
            {
                why.Add(mark);
                if (r < rank) (rank, since, sort, advice, act) = (r, s, days, a, button);
            }
            var off = o.Is(AdFlags.Disabled);
            var seen = o.LastLogon > 0 ? o.LastLogon : o.Created;
            var idle = seen > 0 ? Days(seen, now) : 0;
            if (o.Is(AdFlags.Locked))
            {
                if (locks.TryGetValue(tree.SamOf(i), out var l) && l.Device is { Length: > 0 } device)
                {
                    from = devices.TryGetValue(device, out var d) ? new(d.Id, d.Name, d.Online) : new(Guid.Empty, device, false);
                    Add(0, new("locked", "Gesperrt", "bad"), "", Days(o.LockedAt, now), "Falsches Kennwort kommt von", "unlock");
                }
                else Add(0, new("locked", "Gesperrt", "bad"), "", Days(o.LockedAt, now), "Woher das falsche Kennwort kam, steht nicht im Protokoll des Servers.", "unlock");
                since = o.LockedAt > 0 ? DaysText(Days(o.LockedAt, now)) : "—";
            }
            if (o.Kind == AdObjectKinds.User && !off)
            {
                if (o.PasswordEnds > 0 && o.PasswordEnds < t) Add(1, new("expired", "Kennwort abgelaufen", "warn"), DaysText(Days(o.PasswordEnds, now)), Days(o.PasswordEnds, now), "Kennwort zurücksetzen", "password");
                if (o.Ends > 0 && o.Ends < t) Add(2, new("ended", "Konto abgelaufen", "warn"), DaysText(Days(o.Ends, now)), Days(o.Ends, now), "Datum verlängern oder Konto deaktivieren", "disable");
                if (Soon(o, now)) { var left = (int)Math.Ceiling((o.PasswordEnds - t) / 86400.0); Add(3, new("soon", "Läuft bald ab", "info"), left == 1 ? "Morgen" : $"In {left} Tagen", -left, "Benutzer erinnern", "password"); }
                if (idle > staleDays) Add(4, new("stale", o.LastLogon > 0 ? "Nicht angemeldet" : "Nie angemeldet", "warn"), DaysText(idle), idle, o.Is(AdFlags.Service) || o.Is(AdFlags.NeverExpires) ? "Prüfen, ob ein Gerät oder Dienst es noch nutzt" : "Deaktivieren", "disable");
                if (o.Is(AdFlags.NoPassword)) Add(5, new("nopass", "Kein Kennwort nötig", "warn"), "—", 0, "Kennwort setzen, dann gilt wieder die Regel der Domäne", "password");
                if (o.Is(AdFlags.NoAes)) Add(6, new("aes", "Keine AES-Schlüssel", "warn"), Age(o), Old(o), "Kennwort neu setzen, dabei entstehen neue Schlüssel", "password");
                if (o.Is(AdFlags.NeverExpires)) Add(7, new("never", "Läuft nie ab", "info"), Age(o), Old(o), o.Is(AdFlags.Admin) ? "Braucht es wirklich Domänen-Admin?" : "Nur für Dienste in Ordnung, nicht für Menschen", null);
                if (o.Is(AdFlags.Admin)) Add(8, new("admin", "Domänen-Admin", "info"), Age(o), Old(o), o.Rid == 500 ? "Nur für den Notfall nutzen" : "Zum Arbeiten ein zweites Konto ohne Admin-Rechte nehmen", null);
            }
            else if (o.Kind == AdObjectKinds.Computer && !o.Is(AdFlags.Controller))
            {
                if (idle > staleDays) Add(4, new("stale", o.LastLogon > 0 ? "Nicht angemeldet" : "Nie angemeldet", "warn"), DaysText(idle), idle, off || idle > 365 ? "Computerkonto löschen" : "Deaktivieren", off || idle > 365 ? "delete" : "disable");
                if (!off && o.Is(AdFlags.NoAes)) Add(6, new("aes", "Keine AES-Schlüssel", "warn"), Age(o), Old(o), "Erlaubte Verschlüsselung am Computer prüfen", null);
            }
            if (why.Count > 0) rows.Add((rank, new(Row(tree, i, devices, now), why, since, sort, advice, from, act)));
            string Age(AdObjectDto x) => x.PasswordSet <= 0 ? "—" : Days(x.PasswordSet, now) switch { <= 0 => "Kennwort von heute", 1 => "Kennwort 1 Tag alt", var d => $"Kennwort {d} Tage alt" };
            double Old(AdObjectDto x) => x.PasswordSet > 0 ? Days(x.PasswordSet, now) : 0;
        }
        return [.. rows.OrderBy(r => r.Rank).ThenByDescending(r => r.Row.Sort).ThenBy(r => r.Row.Row.Name, StringComparer.CurrentCultureIgnoreCase).Select(r => r.Row)];
    }

    // ---- Replikation ----
    private static string Host(string name) => name.Split('.')[0].ToUpperInvariant();
    public static string Partition(string key) => key switch { "domain" => "Domäne", "config" => "Konfiguration", "schema" => "Schema", "domaindns" => "DNS der Domäne", "forestdns" => "DNS der Gesamtstruktur", _ => key };

    /// <summary>Häufige Fehlernummern beim Abgleich: was los ist und was hilft.</summary>
    public static (string What, string Help) ReplicationError(int code, string from, string to) => code switch
    {
        1722 or 1727 or 1753 => ($"{to} erreicht {from} nicht (Fehler {code}, RPC-Server nicht verfügbar).", "Prüfe, ob der Server läuft, ob sein DNS-Eintrag stimmt und ob eine Firewall dazwischen sperrt."),
        1256 => ($"{to} hat {from} zuletzt nicht erreicht und wartet mit dem nächsten Versuch (Fehler 1256).", "Der eigentliche Grund steht bei einem anderen Bereich. Prüfe, ob der Server läuft."),
        8524 or 8525 or 9002 or 11001 => ($"{to} findet {from} nicht im DNS (Fehler {code}).", "Prüfe die DNS-Einträge unter _msdcs und starte auf dem anderen Server den Dienst „Netlogon“ neu, er trägt sie wieder ein."),
        8453 or 5 or 8452 => ($"{from} lässt den Abgleich nicht zu (Fehler {code}, Zugriff verweigert).", "Meist passt das Kennwort eines Servers nicht mehr zu seinem Konto oder die Uhrzeit weicht mehr als 5 Minuten ab."),
        1396 or -2146893022 or 1326 or 1908 => ($"{to} kann sich bei {from} nicht anmelden (Fehler {code}).", "Meist passt das Kennwort eines Servers nicht mehr zu seinem Konto oder die Uhrzeit weicht mehr als 5 Minuten ab."),
        8456 or 8457 => ($"Der Abgleich ist auf einem der Server ausgeschaltet (Fehler {code}).", "Windows schaltet ihn ab, wenn ein Server aus einem alten Abbild zurückgeholt wurde. Dann hilft nur, ihn neu als Domänencontroller aufzusetzen."),
        8606 or 8464 => ($"Auf {from} liegen Objekte, die es sonst nicht mehr gibt (Fehler {code}).", "Entfernen lassen sie sich mit „repadmin /removelingeringobjects“."),
        8614 => ($"{from} hat sich zu lange nicht abgeglichen und darf nicht mehr (Fehler 8614).", "Der Server muss als Domänencontroller entfernt und neu aufgesetzt werden."),
        8451 or 8442 => ($"Die Datenbank des Verzeichnisses meldet einen Fehler (Fehler {code}).", "Prüfe den Datenträger des Servers und die Ereignisanzeige unter „Directory Service“."),
        _ => ($"Der Abgleich von {from} nach {to} meldet Fehler {code}.", "Einzelheiten stehen in der Ereignisanzeige des Servers unter „Directory Service“."),
    };

    /// <summary>Server, deren Änderungen nicht mehr ankommen, mit dem Fehler, der am meisten sagt.</summary>
    public static List<(string From, string To, AdReplicationLinkDto Link)> Broken(AdReplicationDto? r) => [.. (r?.Links ?? []).Where(l => l.Result != 0 && l.Failures > 0)
        .GroupBy(l => (From: Host(l.From), To: Host(l.To))).Select(g => (g.Key.From, g.Key.To, g.OrderBy(l => l.Result == 1256 ? 1 : 0).ThenBy(l => l.LastSuccess ?? DateTimeOffset.MinValue).First()))];

    // ---- Übersicht ----
    public static List<AdIssue> Issues(AdWorld w, IReadOnlyDictionary<string, AdDevice> devices, DateTimeOffset now)
    {
        var (bad, warn, info) = (new List<AdIssue>(), new List<AdIssue>(), new List<AdIssue>());
        var b = w.Base;
        foreach (var (from, to, l) in Broken(w.Replication))
        {
            var (what, _) = ReplicationError(l.Result, from, to);
            var text = $"{what} Neue Kennwörter und andere Änderungen kommen so nicht überall an.";
            bad.Add(l.LastSuccess is { } at && (now - at).TotalDays >= 1 ? new("bad", (int)(now - at).TotalDays == 1 ? $"{from} gleicht sich seit gestern nicht mehr ab" : $"{from} gleicht sich seit {(int)(now - at).TotalDays} Tagen nicht mehr ab", text, "rep")
                : new("bad", $"{from} gleicht sich gerade nicht ab", text, "rep"));
        }
        if (w.Replication?.Error is { } error) warn.Add(new("warn", "Die Replikation lässt sich nicht prüfen", error, "rep"));
        foreach (var c in b?.Controllers.Where(c => c.Reachable == false && !bad.Exists(i => i.Title.StartsWith(Host(c.Name) + " ", StringComparison.Ordinal))) ?? [])
        {
            var roles = b!.Roles.Where(r => r.Value.Equals(c.Name, StringComparison.OrdinalIgnoreCase)).Select(r => AdRoles.Title(r.Key)).ToList();
            bad.Add(new("bad", $"{Host(c.Name)} antwortet nicht", roles.Count == 0 ? "Der Domänencontroller ist nicht erreichbar." : $"Der Domänencontroller ist nicht erreichbar. Er hat diese Betriebsmasterrollen: {string.Join(", ", roles)}.", "rep"));
        }
        foreach (var (service, state) in b?.Services ?? new Dictionary<string, string>())
            if (!state.Equals("Running", StringComparison.OrdinalIgnoreCase)) bad.Add(new("bad", $"Der Dienst „{service}“ läuft nicht", "Ohne ihn funktionieren Anmeldungen oder das Verzeichnis nur zum Teil. Bitte den Dienst auf dem Server starten."));

        if (w.Tree is { } tree)
        {
            var accounts = Accounts(tree, b, devices, StaleDays, now);
            List<AdAccountRow> With(string key) => [.. accounts.Where(a => a.Why.Any(m => m.Key == key))];
            string Names(List<AdAccountRow> list) => string.Join(", ", list.Take(3).Select(a => a.From is { } f ? $"{a.Row.Sam} (wegen {f.Name})" : a.Row.Sam)) + (list.Count > 3 ? " …" : "");
            if (With("locked") is { Count: > 0 } locked) warn.Add(new("warn", locked.Count == 1 ? "1 Konto ist gesperrt" : $"{locked.Count} Konten sind gesperrt", Names(locked), "acc:locked"));
            if (With("aes") is { Count: > 0 } aes) warn.Add(new("warn", aes.Count == 1 ? $"Das Konto {aes[0].Row.Sam} hat keine AES-Schlüssel" : $"{aes.Count} Konten haben keine AES-Schlüssel",
                (aes.Count == 1 ? "" : Names(aes) + ". ") + "Windows lehnt solche Anmeldungen seit den Updates von 2026 ab. Meist reicht es, das Kennwort des Kontos neu zu setzen.", "acc:aes"));
            if (With("nopass") is { Count: > 0 } nopass) warn.Add(new("warn", nopass.Count == 1 ? $"Das Konto {nopass[0].Row.Sam} braucht kein Kennwort" : $"{nopass.Count} Konten brauchen kein Kennwort", "Sie dürfen ein leeres Kennwort haben, egal was die Regel der Domäne sagt.", "acc:nopass"));
            if (With("expired") is { Count: > 0 } expired) info.Add(new("info", expired.Count == 1 ? "1 Kennwort ist abgelaufen" : $"{expired.Count} Kennwörter sind abgelaufen", Names(expired), "acc:expired"));
            if (With("stale") is { Count: > 0 } stale)
            {
                var (users, pcs) = (stale.Count(a => a.Row.Kind == AdObjectKinds.User), stale.Count(a => a.Row.Kind == AdObjectKinds.Computer));
                info.Add(new("info", stale.Count == 1 ? $"1 Konto ist seit über {StaleDays} Tagen nicht angemeldet" : $"{stale.Count} Konten sind seit über {StaleDays} Tagen nicht angemeldet", $"{users} Benutzer und {pcs} Computer", "acc:stale"));
            }
            if (Query(tree, "noagent", devices, now).Count() is > 0 and var missing) info.Add(new("info", missing == 1 ? "Auf 1 Computer fehlt der Bastion-Agent" : $"Auf {missing} Computern fehlt der Bastion-Agent", "Sie haben sich in den letzten 90 Tagen angemeldet, stehen aber nicht in Bastion.", "dir:noagent"));
            if (tree.FindRid(501, AdObjectKinds.User) is >= 0 and var guest && !tree[guest].Is(AdFlags.Disabled)) warn.Add(new("warn", "Das Gastkonto ist eingeschaltet", "Damit kommt jeder ohne Kennwort ins Netz. Schalte es aus, wenn es niemand ausdrücklich braucht.", "dir:" + tree[guest].Id));
            if (tree.Total > tree.Items.Count) info.Add(new("info", $"Bastion zeigt {tree.Items.Count} von {tree.Total} Objekten", "Mehr liest der Agent nicht ein, damit der Server nicht zu lange beschäftigt ist."));
        }
        if (b?.KrbtgtChanged is { } krb && (now - krb).TotalDays is > 180 and var age) warn.Add(new("warn", $"Das Kennwort von krbtgt ist {(int)age} Tage alt",
            "Microsoft empfiehlt einen Wechsel alle 180 Tage. Bastion zeigt es nur an, der Wechsel braucht zwei Schritte mit Abstand.", Help:
            [
                "Mit dem Kennwort des Kontos „krbtgt“ unterschreibt die Domäne alle Anmeldungen. Wer es kennt, kann sich als jeder ausgeben.",
                "Prüfe zuerst unter „Replikation“, ob sich alle Domänencontroller abgleichen.",
                "Setze das Kennwort von „krbtgt“ einmal neu, zum Beispiel über die Fernwartung in „Active Directory-Benutzer und -Computer“. Windows denkt sich dabei selbst ein Kennwort aus.",
                "Warte mindestens 10 Stunden, besser einen Tag. So lange gelten alte Anmeldungen noch.",
                "Setze es ein zweites Mal neu. Erst danach ist das alte Kennwort wertlos. Zweimal direkt hintereinander würde alle abmelden.",
            ]));
        if (b?.Bin == false) warn.Add(new("warn", "Der Papierkorb ist aus", "Gelöschte Konten sind damit endgültig weg, samt ihren Gruppen.", "bin"));
        var behind = (w.Policies?.Items ?? []).Where(p => p.Behind is { Count: > 0 }).ToList();
        if (behind.Count > 0) warn.Add(new("warn", behind.Count == 1 ? $"„{behind[0].Name}“ ist nicht auf allen Servern gleich" : $"{behind.Count} Gruppenrichtlinien sind nicht auf allen Servern gleich",
            $"{string.Join(", ", behind.SelectMany(p => p.Behind!).Select(Host).Distinct())} hat einen alten Stand. Geräte bekommen dort andere Einstellungen.", "pol"));
        if (b is not null && b.Controllers.Count(c => !c.ReadOnly) == 1) info.Add(new("info", "Es gibt nur einen Domänencontroller", "Fällt er aus, kann sich niemand mehr anmelden. Ein zweiter gleicht das Verzeichnis von selbst ab."));
        foreach (var hint in b?.Hints ?? []) info.Add(new("info", "Etwas ließ sich nicht lesen", hint));
        return [.. bad, .. warn, .. info];
    }

    public static string LevelName(int? level) => level switch { 0 => "Windows 2000", 2 => "Windows Server 2003", 3 => "Windows Server 2008", 4 => "Windows Server 2008 R2", 5 => "Windows Server 2012", 6 => "Windows Server 2012 R2", 7 => "Windows Server 2016", 10 => "Windows Server 2025", null => "—", _ => level.Value.ToString(CultureInfo.InvariantCulture) };
    public static string HostName(string name) => Host(name);
}
