using System.Text.Json;

namespace Bastion.Server.Errors;

/// <summary>Ein Fehler des Servers für „Über …“ → „Fehler-Protokoll“ (ab 0.98.0). Kommt er wieder, steigt nur die Anzahl.</summary>
public sealed class ServerErrorEntity
{
    public Guid Id { get; set; }
    /// <summary>Prüfsumme über alles, was gleiche Fehler gemeinsam haben, siehe <see cref="ErrorFact.Fingerprint"/>.</summary>
    public string Fingerprint { get; set; } = "";
    /// <summary>Woher er kommt, siehe <see cref="ErrorSources"/>.</summary>
    public string Source { get; set; } = "";
    /// <summary>Antwort des Servers, 0 = keine, etwa im Hintergrund.</summary>
    public int Status { get; set; }
    /// <summary>GET, POST und so weiter, sonst leer.</summary>
    public string Method { get; set; } = "";
    /// <summary>Weg ohne Ids und ohne Angaben hinter dem Fragezeichen, Name der Meldung vom Agent oder die Aufgabe im Hintergrund.</summary>
    public string Address { get; set; } = "";
    /// <summary>Art der Ausnahme, leer = keine.</summary>
    public string Exception { get; set; } = "";
    /// <summary>Fehlercode der Datenbank oder ein eigenes Kürzel, etwa <see cref="ErrorFact.OldForm"/>.</summary>
    public string Code { get; set; } = "";
    /// <summary>Grund, den der Server genannt hat, etwa das fehlende Recht.</summary>
    public string Message { get; set; } = "";
    /// <summary>Wer betroffen war, der Letzte zuerst: Liste von <see cref="ErrorWho"/> als JSON.</summary>
    public string WhoJson { get; set; } = "[]";
    public long Count { get; set; }
    public DateTimeOffset FirstUtc { get; set; }
    public DateTimeOffset LastUtc { get; set; }
    /// <summary>Version des Servers beim letzten Mal.</summary>
    public string Version { get; set; } = "";
    /// <summary>Ausnahme mit allen Zeilen, Zugangsdaten unkenntlich.</summary>
    public string Detail { get; set; } = "";
}

public static class ErrorSources
{
    /// <summary>Seite, API oder Download.</summary>
    public const string Request = "request";
    /// <summary>Etwas, das ein Agent über seine Verbindung gemeldet hat.</summary>
    public const string Agent = "agent";
    /// <summary>Aufgabe, die der Server von selbst erledigt.</summary>
    public const string Task = "task";
}

/// <summary>Wer einen Fehler erlebt hat: Benutzer, API-Key, KI-Programm, Gerät, Adresse oder Bastion selbst.</summary>
/// <param name="Id">Bei Geräten, für den Link.</param>
public sealed record ErrorWho(string Kind, string Name, Guid? Id = null)
{
    public const string User = "user", Key = "key", Program = "program", Device = "device", Ip = "ip", Server = "server";
    /// <summary>So viele merkt sich ein Eintrag.</summary>
    public const int Max = 20;
    public static readonly ErrorWho Bastion = new(Server, "Bastion");

    public bool Same(ErrorWho other) => Kind == other.Kind && (Id is { } id ? id == other.Id : Name == other.Name);

    /// <summary>Der Neue steht vorn, jeder nur einmal.</summary>
    public static List<ErrorWho> Merge(IEnumerable<ErrorWho> newer, IEnumerable<ErrorWho> older)
    {
        List<ErrorWho> all = [];
        foreach (var who in newer.Concat(older)) if (all.Count < Max && !all.Exists(w => w.Same(who))) all.Add(who);
        return all;
    }

    public static List<ErrorWho> Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<List<ErrorWho>>(json ?? "[]", JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string Json(IEnumerable<ErrorWho> all) => JsonSerializer.Serialize(all, JsonSerializerOptions.Web);
}
