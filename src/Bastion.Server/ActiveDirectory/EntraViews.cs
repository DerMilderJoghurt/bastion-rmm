using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <param name="Title">Was los ist, in wenigen Worten.</param>
/// <param name="Text">Dasselbe mit den Einzelheiten dieses Objekts.</param>
/// <param name="Raw">Meldung von Microsoft, unverändert.</param>
public sealed record EntraErrorRow(string Id, string Name, string? Account, string Kind, string? ObjectId, string Title, string? Text, string Help, DateTimeOffset? Since, string Code, [property: AsIs] string? Raw);

/// <summary>Entra Connect in einfachen Worten: Fehler samt Lösung und was an der Installation auffällt (ab 0.103.0).</summary>
public static class EntraViews
{
    public static EntraErrorRow Row(EntraErrorDto e)
    {
        var (title, text, help) = Explain(e);
        return new(e.Id, e.Name, e.Account, e.Kind ?? AdObjectKinds.Foreign, e.ObjectId, title, text, help, e.Since, e.Code, e.Detail);
    }

    private static string Attribute(string? name) => name?.ToLowerInvariant() switch
    {
        "proxyaddresses" or "mail" => "E-Mail-Adresse", "userprincipalname" => "Anmeldename", "onpremisessecurityidentifier" => "Kennung im Active Directory", null or "" => "Angabe", _ => name!,
    };

    internal static (string Title, string? Text, string Help) Explain(EntraErrorDto e)
    {
        var code = e.Code;
        bool Is(string part) => code.Contains(part, StringComparison.OrdinalIgnoreCase);
        var what = Attribute(e.Attribute);
        var value = e.Value is { Length: > 0 } v ? v[(v.IndexOf(':') + 1)..] : null;
        if (Is("AttributeValueMustBeUnique") || Is("QuarantinedAttribute")) return ($"{what} doppelt vergeben", value is null ? "In Entra benutzt schon ein anderes Objekt denselben Wert." : $"„{value}“ gehört in Entra schon zu einem anderen Objekt.",
            "Den Wert bei einem der beiden entfernen, dann neu abgleichen.");
        if (Is("InvalidSoftMatch")) return ($"{what} schon vergeben", value is null ? "In Entra gibt es ein Objekt mit denselben Angaben, das schon zu einem anderen Konto gehört." : $"In Entra gibt es schon ein anderes Objekt mit „{value}“.",
            "Das doppelte Objekt in Entra umbenennen oder löschen, oder den Wert im Active Directory ändern.");
        if (Is("InvalidHardMatch")) return ("Gehört in Entra schon zu einem anderen Konto", "Das Konto in Entra ist fest mit einem anderen Objekt verbunden. Das passiert oft, wenn ein Konto gelöscht und neu angelegt oder in eine andere Domäne verschoben wurde.",
            "In Entra die alte Verbindung (ImmutableId) des Kontos prüfen und leeren, dann neu abgleichen.");
        if (Is("ObjectTypeMismatch")) return ("Gleiche Adresse, andere Art", "In Entra gibt es unter dieser Adresse ein Objekt anderer Art, zum Beispiel eine Gruppe statt eines Benutzers.", "Eines der beiden umbenennen oder ihm eine andere Adresse geben.");
        if (Is("DataValidationFailed")) return ($"{what} ist ungültig", value is null ? "Eine Angabe enthält Zeichen, die Entra nicht annimmt, oder hat das falsche Format." : $"Entra nimmt „{value}“ nicht an.", "Die Angabe im Active Directory berichtigen: keine Umlaute, Leerzeichen oder Sonderzeichen im Anmeldenamen und in Mailadressen.");
        if (Is("LargeObject") || Is("ExceededAllowedLength")) return ("Zu viele oder zu lange Werte", $"„{e.Attribute ?? "Ein Attribut"}“ ist größer, als Entra erlaubt. Bei Zertifikaten sind es höchstens 15.", "Alte Werte im Active Directory entfernen, meist abgelaufene Zertifikate in „userCertificate“.");
        if (Is("DeletingCloudOnlyObject")) return ("Das Konto gibt es nur noch in Entra", "Es wurde in Entra in ein reines Cloud-Konto umgewandelt, Entra Connect möchte es löschen.", "Nichts tun, wenn das so gewollt ist. Der Fehler verschwindet nach einem vollständigen Abgleich.");
        if (Is("AdminRole") || (e.Detail?.Contains("admin", StringComparison.OrdinalIgnoreCase) == true && Is("Match"))) return ("In Entra ein Admin-Konto", "Mit Admin-Konten in Entra verbindet Entra Connect aus Sicherheitsgründen kein Konto von selbst.", "Dem Konto in Entra kurz die Admin-Rolle nehmen, abgleichen und sie danach wieder geben.");
        if (Is("FederatedDomainChange")) return ("Wechsel zwischen zwei verbundenen Domänen", "Der Anmeldename wechselt von einer Domäne mit eigener Anmeldung zu einer anderen.", "Den Anmeldenamen erst auf die Adresse mit „onmicrosoft.com“ ändern, abgleichen, dann auf die neue Domäne.");
        if (Is("AccessDenied") || Is("permission")) return ("Entra Connect darf das nicht", "Das Konto von Entra Connect hat für dieses Objekt nicht genug Rechte.", "Im Active Directory am Objekt unter „Sicherheit“ die Vererbung einschalten.");
        if (Is("dn-attributes-failure") || Is("reference")) return ("Verweis auf ein fehlendes Objekt", "Das Objekt verweist auf ein anderes, das Entra Connect nicht mit abgleicht.", "Prüfen, ob das andere Objekt in einem Ordner liegt, der abgeglichen wird.");
        return ("Entra nimmt das Objekt nicht an", null, "Die Meldung von Microsoft hilft weiter, du siehst sie mit einem Klick auf die Zeile.");
    }

    /// <summary>Name eines Schritts in Worten. Unbekannte Namen bleiben, wie Entra Connect sie nennt.</summary>
    public static string Step(string profile) => profile.Trim().ToLowerInvariant() switch
    {
        "delta import" => "Änderungen einlesen",
        "delta synchronization" => "Änderungen abgleichen",
        "full import" => "Alles einlesen",
        "full synchronization" => "Alles abgleichen",
        "export" => "Übertragen",
        _ => profile,
    };

    /// <summary>Ergebnis eines Laufs in Worten.</summary>
    public static AdMark Result(EntraRunDto r)
    {
        bool Is(string part) => r.Text?.Contains(part, StringComparison.OrdinalIgnoreCase) == true;
        return r.Result switch
        {
            "running" => new("running", "Läuft gerade", "info"),
            "ok" => new("ok", "In Ordnung", "ok"),
            "errors" => new("errors", r.Errors switch { 0 => "Mit Fehlern", 1 => "Mit 1 Fehler", _ => $"Mit {r.Errors} Fehlern" }, "warn"),
            _ when Is("deletion-threshold") => new("stopped", "Angehalten: zu viele Löschungen", "bad"),
            _ when Is("server-down") || Is("connection") || Is("no-start-connection") => new("failed", "Nicht erreichbar", "bad"),
            _ when Is("credentials") || Is("logon") => new("failed", "Anmeldung abgelehnt", "bad"),
            _ when Is("no-start") => new("failed", "Nicht gestartet", "bad"),
            _ => new("failed", "Gescheitert", "bad"),
        };
    }

    public static EntraRunDto? Last(EntraSyncDto s) => s.Runs?.FirstOrDefault(r => r.Result != "running");

    /// <summary>Zu alt für den Abgleich ab dem 07.04.2027?</summary>
    public static bool TooOld(EntraSyncDto s) => Version.TryParse(s.Version, out var v) && v < Version.Parse(EntraSyncDto.NeededVersion);

    /// <summary>So lange ohne Abgleich ist nicht mehr normal.</summary>
    public static bool Overdue(EntraSyncDto s, DateTimeOffset now) => s.Kind == "connect" && s.Enabled == true && !(s.Staging == true) && Last(s) is { } r && now - r.Start > TimeSpan.FromMinutes(Math.Max(180, (s.EveryMinutes ?? 30) * 4));

    /// <summary>Zustand in einem Satz, das Schlimmste zuerst.</summary>
    public static AdMark State(EntraSyncDto s, DateTimeOffset now) => s switch
    {
        { Service: "missing" } => new("missing", "Dienst fehlt", "bad"),
        { Service: not "running" } => new("service", "Dienst läuft nicht", "bad"),
        { Kind: "cloud" } => new("ok", "Agent läuft", "ok"),
        { Stopped: not null } => new("stopped", "Angehalten: zu viele Löschungen", "bad"),
        { Staging: true } => new("staging", "Staging", "outline"),
        { Enabled: false } => new("off", "Abgleich ist angehalten", "warn"),
        _ when Last(s) is { Result: "failed" } => new("failed", "Letzter Abgleich gescheitert", "bad"),
        _ when Overdue(s, now) => new("late", "Gleicht nicht mehr ab", "bad"),
        _ => new("ok", "Gleicht ab", "ok"),
    };

    public static List<AdIssue> Issues(EntraSyncDto s, DateTimeOffset now)
    {
        var list = new List<AdIssue>();
        if (s.Kind == "cloud")
        {
            if (s.Service != "running") list.Add(new("bad", "Der Agent von Entra Cloud Sync läuft nicht", "Starte auf dem Server den Dienst „Microsoft Entra Provisioning Agent“."));
            return list;
        }
        if (s.Service != "running") list.Add(new("bad", "Der Dienst „ADSync“ läuft nicht", "Solange gleicht der Server nichts ab. Starte den Dienst, und sieh in der Ereignisanzeige nach, falls er nicht startet."));
        if (s.Stopped is { } stop) list.Add(new("bad", stop.Deletes is { } n && stop.Limit is { } max ? $"Der Abgleich würde {n} Objekte in Entra löschen, erlaubt sind {max}" : "Der Abgleich würde zu viele Objekte in Entra löschen",
            "Meist wurde ein Ordner verschoben oder aus dem Abgleich genommen. Prüfe das zuerst. Bastion hebt diese Bremse nicht auf."));
        else if (Last(s) is { Result: "failed" } last) list.Add(new("bad", "Der letzte Abgleich ist gescheitert", Result(last).Text switch
        {
            "Nicht erreichbar" => "Entra oder der Domänencontroller war nicht erreichbar. Prüfe die Internetverbindung des Servers und ob ein Proxy oder eine Firewall dazwischen sperrt.",
            "Anmeldung abgelehnt" => "Das Konto oder die App von Entra Connect durfte sich nicht anmelden. Öffne auf dem Server den Assistenten von Entra Connect und melde dich neu an.",
            _ => "Unter „Läufe“ steht, welcher Schritt gescheitert ist.",
        }, "run"));
        if (Overdue(s, now)) list.Add(new("bad", "Der Abgleich läuft nicht mehr von selbst", "Er ist eingeschaltet, hat aber länger nicht begonnen. Starte den Dienst „ADSync“ neu.", "run"));
        if (s.Errors is { Count: > 0 } errors) list.Add(new("bad", errors.Count == 1 ? "1 Objekt kommt nicht in Entra an" : $"{errors.Count} Objekte kommen nicht in Entra an",
            string.Join(", ", errors.Take(3).Select(e => e.Name)) + (errors.Count > 3 ? " …" : ""), "err"));
        if (s.Enabled == false && s.Staging != true) list.Add(new("warn", "Der Abgleich ist angehalten", "Neue Benutzer und Änderungen an Gruppen kommen nicht in Entra an, bis ihn jemand wieder einschaltet."));
        if (s.Suspended) list.Add(new("warn", "Der Assistent von Entra Connect ist offen", "Solange gleicht der Server nicht ab. Schließe ihn auf dem Server."));
        if (TooOld(s) || s.AppSignIn == false && s.Staging != true)
        {
            var past = now >= EntraSyncDto.NeededFrom;
            list.Add(new(past ? "bad" : "warn", past ? "Diese Version darf nicht mehr abgleichen" : "Ab dem 07.04.2027 gleicht diese Version nicht mehr ab",
                TooOld(s) ? $"Microsoft verlangt dann mindestens {EntraSyncDto.NeededVersion} und die Anmeldung über eine App. Beides macht der Assistent von Entra Connect auf dem Server." : "Die Version passt, aber der Server meldet sich noch über ein Konto statt über eine App an. Das stellt der Assistent von Entra Connect um.", Help:
                [
                    "Lade das aktuelle Entra Connect aus dem Entra-Portal unter „Entra Connect“ → „Connect Sync“.",
                    "Starte es auf diesem Server, zum Beispiel über die Fernwartung. Es erkennt die alte Version und aktualisiert sie, deine Einstellungen bleiben.",
                    "Melde dich im Assistenten mit einem Konto an, das in Entra „Hybrididentitätsadministrator“ ist.",
                    "Öffne danach den Assistenten noch einmal und stelle unter „Anwendungsbasierte Authentifizierung“ auf die App um, falls er es nicht schon getan hat.",
                    "Danach hier auf „Jetzt abgleichen“ klicken und prüfen, ob es klappt.",
                ]));
        }
        if (s.PasswordSync == true && s.PasswordUtc is { } p && (now - p).TotalHours > 3) list.Add(new("warn", "Kennwörter werden gerade nicht übertragen", "Neue Kennwörter gelten so nur im eigenen Netz. Starte den Dienst „ADSync“ neu, danach überträgt er sie wieder."));
        if (s.DatabaseMb is > 8000) list.Add(new("warn", "Die Datenbank ist fast voll", "Die mitgelieferte Datenbank endet bei 10 GB, dann bleibt der Abgleich stehen. Alte Läufe löschen schafft Platz."));
        if (s.Problem is { } problem) list.Add(new("warn", "Etwas ließ sich nicht lesen", problem));
        return list;
    }
}
