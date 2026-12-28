using Bastion.Shared.Contracts;
using static Bastion.Server.ServerRoles.Services.InsightBuilder;

namespace Bastion.Server.ServerRoles.Services;

public static partial class ServiceInsights
{
    private static string Cluster(InsightBuilder i)
    {
        var (nodes, roles, disks) = (i.Rows("nodes"), i.Rows("roles"), i.Rows("disks"));
        var up = nodes.Where(n => Text(n, "stateKey") == "Up").ToList();
        foreach (var n in nodes.Where(n => Text(n, "stateKey") == "Down")) i.Bad($"Der Knoten {Text(n, "title")} ist ausgefallen", "Seine Rollen laufen auf den anderen Knoten weiter, solange dort Platz ist.", "nodes", Text(n, "id"));
        foreach (var n in nodes.Where(n => Text(n, "stateKey") == "Paused")) i.Warn($"Der Knoten {Text(n, "title")} ist angehalten", "Er nimmt keine Rollen an. Fällt jetzt ein anderer aus, fehlt er.", "nodes", Text(n, "id"), "node.resume");
        foreach (var r in roles.Where(r => Text(r, "stateKey") == "Failed").Take(5)) i.Bad($"„{Text(r, "title")}“ ist fehlgeschlagen", Text(r, "reason") is { Length: > 0 } why ? why : "Der Cluster hat es mehrmals versucht und dann aufgegeben.", "roles", Text(r, "id"), "role.start");
        foreach (var r in roles.Where(r => Text(r, "stateKey") == "PartialOnline").Take(3)) i.Warn($"„{Text(r, "title")}“ läuft nur teilweise", Text(r, "reason"), "roles", Text(r, "id"));
        foreach (var d in disks.Where(d => Text(d, "tone") == "bad").Take(5)) i.Bad($"Der Datenträger „{Text(d, "title")}“ ist ausgefallen", "Alles, was darauf liegt, steht.", "disks", Text(d, "id"));
        foreach (var d in disks.Where(d => Text(d, "tone") == "warn").Take(3)) i.Warn($"„{Text(d, "title")}“ ist langsam", $"Zugriffe laufen über das Netzwerk statt direkt.{(Text(d, "reason") is { Length: > 0 } why ? " " + why : "")}", "disks", Text(d, "id"));
        foreach (var d in disks.Where(d => Number(d, "used") >= 80).OrderByDescending(d => Number(d, "used")).Take(5))
            if (Number(d, "used") >= 90) i.Bad($"„{Text(d, "title")}“ ist zu {N(Math.Floor(Number(d, "used")!.Value))} % voll", "Ist es ganz voll, halten alle VMs darauf an.", "disks", Text(d, "id")); else i.Warn($"„{Text(d, "title")}“ ist zu {N(Math.Floor(Number(d, "used")!.Value))} % voll", $"Es sind noch {Bytes(Number(d, "free") ?? 0)} frei.", "disks", Text(d, "id"));
        foreach (var n in i.Rows("networks").Where(n => Text(n, "tone") == "bad").Take(3)) i.Warn($"Netzwerk „{Text(n, "title")}“: {Text(n, "state")}", "Fällt auch das letzte Netzwerk zwischen den Knoten aus, trennt sich der Cluster.", "networks", Text(n, "id"));
        if (i.Yes("witnessOk") == false) i.Bad("Der Zeuge ist nicht erreichbar", $"{i.Text("witness")}. Bei einem Ausfall fehlt seine Stimme.");
        else if (i.Text("witness") == "Keiner" && nodes.Count % 2 == 0 && nodes.Count > 0) i.Warn("Der Cluster hat keinen Zeugen", $"Bei {N(nodes.Count)} Knoten kann ein Ausfall den ganzen Cluster anhalten.");
        // Nur, wenn von allen laufenden Knoten Zahlen da sind.
        if (up.Count > 1 && up.All(n => Number(n, "memory") > 0 && Number(n, "memoryUsed") > 0))
        {
            var (need, rest) = (up.Sum(n => Number(n, "memoryUsed")!.Value), up.Sum(n => Number(n, "memory")!.Value) - up.Max(n => Number(n, "memory")!.Value));
            if (need > rest) i.Bad("Fällt ein Knoten aus, reicht der Speicher nicht", $"Alle zusammen brauchen {Bytes(need)}, die übrigen haben {Bytes(rest)}. Einige Rollen blieben dann aus.", "nodes");
            else if (need > rest * .85) i.Warn("Fällt ein Knoten aus, wird der Speicher knapp", $"Alle zusammen brauchen {Bytes(need)}, die übrigen haben {Bytes(rest)}.", "nodes");
        }

        var online = roles.Count(r => Text(r, "stateKey") == "Online");
        i.Tile("Knoten", $"{N(up.Count)} von {N(nodes.Count)}", "laufen", up.Count < nodes.Count ? "bad" : "", "nodes");
        i.Tile("Rollen", $"{N(online)} von {N(roles.Count)}", "online", roles.Any(r => Text(r, "stateKey") == "Failed") ? "bad" : "", "roles");
        i.Tile("Zeuge", i.Text("witness") is not { } w ? "Unbekannt" : w == "Keiner" ? "Keiner" : i.Yes("witnessOk") == false ? "Weg" : "Erreichbar", i.Text("witness") is { } where && where != "Keiner" ? where : "", i.Yes("witnessOk") == false ? "bad" : "");
        // Mehr als die Hälfte der Stimmen muss bleiben. Der Zeuge zählt mit, wenn der Cluster ihm gerade eine Stimme gibt.
        if (up.Count > 0)
        {
            var votes = up.Count(n => Text(n, "votes") == "Ja") + (i.Yes("witnessOk") == true && i.Number("witnessVote") > 0 ? 1 : 0);
            var spare = Math.Clamp((votes - 1) / 2, 0, up.Count - 1);
            i.Tile("Ausfall verkraftbar", spare == 0 ? "Keiner" : N(spare, "1 Knoten", "Knoten"), spare == 0 ? "beim nächsten steht der Cluster" : "danach steht der Cluster", spare == 0 ? "bad" : "");
        }
        i.Card("Cluster", [F("Name", i.Text("name"), "mono"), F("Domäne", i.Text("domain")), F("Adresse", i.Text("address"), "mono"), F("Dieser Knoten", i.Text("node") is { } me ? me.Equals(i.Text("coordinator"), StringComparison.OrdinalIgnoreCase) ? $"{me}, Koordinator" : me : null), F("Koordinator", i.Text("coordinator")), F("Funktionsebene", i.Text("level")), F("Eigener Speicher (Storage Spaces Direct)", i.Yes("s2d")), F("Letzte Prüfung", i.Time("checked") is { } at ? At(at) : "Nie")]);
        return $"{N(up.Count)} von {N(nodes.Count)} Knoten, {N(roles.Count, "1 Rolle", "Rollen")}";
    }

    private static string Replica(InsightBuilder i)
    {
        var vms = i.Rows("vms");
        foreach (var v in vms)
        {
            var (name, id, other, primary, key) = (Text(v, "title"), Text(v, "id"), Text(v, "device"), Text(v, "side") == "primary", Text(v, "stateKey"));
            var behind = Time(v, "last") is { } last ? i.Now - last : (TimeSpan?)null;
            var late = behind is { TotalHours: >= 1 } b ? b.TotalHours < 48 ? N(Math.Floor(b.TotalHours), "1 Stunde", "Stunden") : N(Math.Floor(b.TotalDays), "1 Tag", "Tage") : "";
            var why = Text(v, "reason") is { Length: > 0 } r ? r + " " : "";
            if (key == "PreparedForFailover") i.Bad($"„{name}“ wartet auf das Umschalten", "Die VM ist aus. Schließ das Umschalten ab oder nimm es zurück.", "vms", id, "failover.cancel");
            else if (key is "FailedOverWaitingCompletion" or "FailedOver") i.Warn($"„{name}“ ist umgeschaltet und ohne Schutz", "Ist der andere Server wieder da, dreh die Richtung um. Dann gibt es wieder eine Kopie.", "vms", id, primary ? "" : "failover.reverse");
            else if (key is "Suspended" or "ResynchronizeSuspended") i.Warn($"Die Replikation von „{name}“ ist angehalten", late.Length > 0 ? $"Der andere Stand ist {late} alt." : "Neue Änderungen kommen drüben nicht an.", "vms", id, "replica.resume");
            else if (key is "Error" or "WaitingForStartResynchronize") i.Bad(key == "Error" ? $"Die Replikation von „{name}“ meldet einen Fehler" : $"„{name}“ braucht einen vollen Abgleich", $"{why}{(late.Length > 0 ? $"Der andere Stand ist {late} alt." : "")}".Trim() is { Length: > 0 } text ? text : "Bis dahin kommen neue Änderungen drüben nicht an.", "vms", id, "replica.resume");
            else if (Text(v, "tone") == "bad" && late.Length > 0) i.Bad($"„{name}“ hängt {late} hinterher", $"{why}{(primary ? $"Fällt dieser Server jetzt aus, fehlt alles seit {At(Time(v, "last")!.Value)}." : $"{other} hat so lange nichts mehr übertragen.")}", "vms", id);
            else if (Text(v, "tone") is "bad" or "warn") i.Warn($"Replikation von „{name}“: {Text(v, "state")}", why.Trim() is { Length: > 0 } text ? text : "Nicht jede Übertragung ist gelungen.", "vms", id);
            if (Number(v, "testing") == 1) i.Info($"Von „{name}“ läuft noch eine Testkopie", "Sie belegt Speicher und Arbeitsspeicher, bis du sie aufräumst.", "vms", id, "replica.testend");
        }
        // Eine Kopie, die nie gestartet wurde, ist nur eine Hoffnung.
        foreach (var v in vms.Where(v => Text(v, "stateKey") == "Replicating" && (Time(v, "test") is not { } at || i.DaysTo(at) < -180)).Take(3))
            i.Warn(Time(v, "test") is { } old ? $"Der letzte Test von „{Text(v, "title")}“ ist {N(-i.DaysTo(old) / 30)} Monate her" : $"„{Text(v, "title")}“ wurde noch nie getestet", "Ob die Kopie im Notfall wirklich startet, zeigt nur ein Testfailover. Der stört den Betrieb nicht.", "vms", Text(v, "id"), "replica.test");
        if (i.Yes("accepts") == true && i.Number("pathFree") is { } free && free < 20d * 1024 * 1024 * 1024) i.Bad("Für Kopien ist kaum noch Platz", $"Im Ordner {i.Text("path")} sind nur noch {Bytes(free)} frei. Ist er voll, bleiben alle Übertragungen stehen.");

        var (outgoing, incoming, ill) = (vms.Count(v => Text(v, "side") == "primary"), vms.Count(v => Text(v, "side") == "replica"), vms.Count(v => Text(v, "tone") is "bad" or "warn"));
        i.Tile("Überträgt", N(outgoing, "1 VM", "VMs"), "auf andere Server", table: "vms");
        i.Tile("Empfängt", N(incoming, "1 VM", "VMs"), "von anderen Servern", table: "vms");
        i.Tile("Mit Problem", N(ill), ill == 0 ? "alles aktuell" : "", ill > 0 ? "bad" : "", "vms");
        i.Tile("Ungeschützt", N(i.Count("free"), "1 VM", "VMs"), "hier ohne Kopie", table: "free");
        i.Card("Kopien von anderen Servern", [F("Annehmen", i.Yes("accepts")), F("Ordner", i.Text("path"), "mono"), F("Frei", i.Number("pathFree") is { } left ? Bytes(left) : null), F("Anmeldung", i.Text("auth")), F("Anschluss", i.Text("port"), "mono")], "server.accept",
            new Dictionary<string, string> { ["on"] = i.Yes("accepts") == false ? "0" : "1", ["path"] = i.Text("path") ?? "", ["port"] = i.Text("port") ?? "80" });
        return vms.Count == 0 ? "Keine VM wird repliziert" : $"{N(vms.Count, "1 VM", "VMs")} repliziert";
    }
}
