namespace Bastion.Shared.Contracts;

/// <summary>Auswahl in einem <see cref="ServiceField"/>.</summary>
public sealed record ServiceChoice(string Key, string Title);

/// <summary>Eine Angabe zu einem Auftrag. Browser, API, Server und Agent prüfen sie nach derselben Beschreibung, siehe <see cref="ServiceRules"/>.</summary>
/// <param name="Type">
/// text, lines (mehrere Zeilen), int, bool ("1" oder "0"), choice, ip, ips (durch Komma), mac, host (Name oder Adresse), path (C:\…), unc (\\Server\…),
/// file (ganzer Pfad unter Windows, Linux oder im Netzwerk), account (DOMÄNE\Name), time (HH:mm), id (Kennung aus einer Zeile),
/// secret (Kennwort: steht nie im Protokoll, wird nie gespeichert und nie vorgemerkt).
/// </param>
/// <param name="From">Spalte der gewählten Zeile, aus der das Feld vorbelegt wird.</param>
/// <param name="Rows">Tabelle, aus deren Zeilen gewählt wird. Der Wert ist dann die id der Zeile.</param>
/// <param name="When">Nur zeigen und prüfen, wenn ein anderes Feld so steht: „feld=wert|wert“.</param>
public sealed record ServiceField(string Key, string Title, string Type = "text", string Hint = "", bool Required = false, string Default = "", string From = "", string Rows = "",
    IReadOnlyList<ServiceChoice>? Choices = null, int Min = 0, int Max = 255, string When = "");

/// <summary>Eine Aktion in einem Dienst (ab 0.105.0). Ohne <see cref="Table"/> gilt sie dem ganzen Dienst, sonst den gewählten Zeilen.</summary>
/// <param name="Title">So steht sie im Menü. Mit „ …“ am Ende öffnet sich vorher ein Fenster.</param>
public sealed record ServiceOp(string Key, string Title, string Icon, string Table = "")
{
    public IReadOnlyList<ServiceField> Fields { get; init; } = [];
    /// <summary>Fragt nur ab und ändert nichts. Die Antwort steht im Fenster.</summary>
    public bool Query { get; init; }
    /// <summary>Abfrage, die im Activity Feed stehen muss, weil sie Daten von Personen zeigt.</summary>
    public bool Noted { get; init; }
    /// <summary>Löscht, unterbricht oder lässt sich nicht zurücknehmen: rot und immer mit Rückfrage.</summary>
    public bool Danger { get; init; }
    /// <summary>Geht für mehrere Zeilen auf einmal.</summary>
    public bool Many { get; init; } = true;
    /// <summary>Neuer Eintrag: Knopf über der Tabelle, braucht keine Zeile.</summary>
    public bool Create { get; init; }
    /// <summary>Als Symbol direkt in der Zeile, sonst nur unter „…“ und im Rechtsklickmenü.</summary>
    public bool Quick { get; init; }
    /// <summary>Was passiert, steht oben im Fenster.</summary>
    public string Text { get; init; } = "";
    /// <summary>Warnung im Fenster.</summary>
    public string Warn { get; init; } = "";
    /// <summary>Nur bei Zeilen, bei denen das stimmt: „spalte=wert|wert“ oder „spalte!=wert“, mehrere durch „;“. Ohne Tabelle zählen die Angaben zum Dienst (<see cref="ServiceStateDto.Facts"/>).</summary>
    public string When { get; init; } = "";
    /// <summary>Warum es bei den übrigen Zeilen nicht geht. Damit bleibt die Aktion im Menü grau stehen, sonst fehlt sie dort.</summary>
    public string Why { get; init; } = "";
    /// <summary>Spalten der Antwort, wenn eine Abfrage Zeilen liefert.</summary>
    public IReadOnlyList<AreaColumn> Columns { get; init; } = [];
    /// <summary>Beschriftung des Knopfs im Fenster.</summary>
    public string Ok { get; init; } = "";
    /// <summary>Abfrage, die das Fenster auf Knopfdruck mit denselben Angaben stellt, um vorher zu prüfen.</summary>
    public string Check { get; init; } = "";
    /// <summary>Kann Stunden dauern: Der Agent antwortet nach höchstens <see cref="ServerServices.LongSeconds"/> Sekunden, arbeitet weiter und führt den Lauf in <see cref="ServerServices.RunTable"/>.</summary>
    public bool Long { get; init; }
    /// <summary>Braucht nur Bastion selbst und steht nicht in Menüs. In der API steht es nur, wenn es eine Abfrage ist.</summary>
    public bool Inner { get; init; }
    /// <summary>
    /// Zwei Server gehören zusammen, zum Beispiel bei der Hyper-V-Replikation: Die Zeile sagt in „side“, welche Seite dieses Gerät ist, und in „partner“, wie das andere heißt.
    /// Der Auftrag läuft dort, wo „side“ diesem Wert entspricht, „both“ = auf beiden. Den Weg zum anderen Gerät findet der Server, siehe ServiceRelay.
    /// </summary>
    public string Side { get; init; } = "";
    /// <summary>So lange darf es am Gerät dauern.</summary>
    public int Seconds { get; init; } = 120;
    /// <summary>Ist das Gerät offline, wird der Auftrag vorgemerkt. Nicht zusammen mit einem Kennwort.</summary>
    public bool Later { get; init; }
}

/// <summary>Eine Tabelle, zugleich ein Unterreiter. Die erste Spalte ist der Name der Zeile. Jede Zeile hat dazu „id“, auf Wunsch „tone“ und „locked“ (Grund, warum sie sich nicht ändern lässt).</summary>
/// <param name="Type">Typen wie in <see cref="SystemAreas"/>, dazu percent (Balken), raw (Text von Windows oder VMware, wird nicht übersetzt), device (Name eines Geräts), sub (klein unter der ersten Spalte).</param>
/// <param name="Filter">Spalten, für die es über der Tabelle eine Auswahl gibt.</param>
public sealed record ServiceTable(string Key, string Title, string None, IReadOnlyList<AreaColumn> Columns, IReadOnlyList<string>? Filter = null);

/// <summary>Ein Dienst im Reiter „Serverrollen“ (ab 0.105.0): seine Tabellen und alles, was sich daran ändern lässt.</summary>
/// <param name="Key">Steht in Adressen, in der API und als „srv.&lt;Key&gt;“ in der Datenbank. Ändert sich nie.</param>
/// <param name="Services">Windows-Dienste mit Klartext, die dazugehören, mit „*“ am Ende auch alle mit diesem Anfang. Sie lassen sich hier starten und neu starten.</param>
public sealed record ServerService(string Key, string Title, string Text, IReadOnlyList<ServiceChoice> Services, IReadOnlyList<ServiceTable> Tables, IReadOnlyList<ServiceOp> Ops)
{
    /// <summary>
    /// Tabelle, deren Zeilen die Instanzen auf dem Gerät sind, leer = es gibt nur eine. Jede andere Zeile sagt in der verborgenen Spalte „instance“, zu welcher sie gehört.
    /// Bei mehreren gibt es über dem Inhalt eine Auswahl. Ein Feld „instance“ in einem Auftrag bekommt die gewählte.
    /// </summary>
    public string Instances { get; init; } = "";
    /// <summary>Tabelle, die keinen eigenen Unterreiter bekommt, solange nur eine Zeile darin steht. Deren Aktionen stehen dann oben.</summary>
    public string Alone { get; init; } = "";
    /// <summary>Höchstens alle so viele Stunden mit dem Inventar neu lesen, 0 = jedes Mal. Live geht immer.</summary>
    public int Hours { get; init; }
    public string Kind => ServerServices.Prefix + Key;
    public ServiceTable? Table(string key) => Tables.FirstOrDefault(t => t.Key == key) ?? ServerServices.Common.FirstOrDefault(t => t.Key == key);
    public ServiceOp? Op(string? key) => Ops.FirstOrDefault(o => o.Key == key) ?? ServerServices.ServiceOps.FirstOrDefault(o => o.Key == key);
    /// <summary>Name einer Aktion samt Dienst und Tabelle, für Protokoll, API und Rechte.</summary>
    public string Name(ServiceOp op) => string.Join(" · ", new[] { Title, op.Create || op.Table.Length == 0 ? "" : Table(op.Table)?.Title ?? "", op.Title.TrimEnd(' ', '…') }.Where(p => p.Length > 0));
    public IEnumerable<ServiceOp> AllOps => Services.Count > 0 ? Ops.Concat(ServerServices.ServiceOps) : Ops;
}

/// <summary>Stand eines Dienstes, wie ihn der Agent meldet und der Server speichert.</summary>
/// <param name="Facts">Einzelne Angaben: Text, Zahl, Ja/Nein oder Zeitpunkt in Millisekunden.</param>
/// <param name="Tables">Tabelle → Zeilen.</param>
/// <param name="Cut">Tabelle → Anzahl aller Zeilen, wenn nicht alle mitkamen.</param>
/// <param name="Errors">Tabelle oder Angabe → warum sie fehlt.</param>
public sealed record ServiceStateDto(Dictionary<string, object?> Facts, Dictionary<string, List<Dictionary<string, object?>>> Tables, Dictionary<string, int>? Cut = null, Dictionary<string, string>? Errors = null);

/// <summary>Antwort auf eine Aktion. Bei einer Abfrage stehen Angaben und Zeilen darin, nach einer Änderung der neue Stand.</summary>
/// <param name="Failed">Zeilen, bei denen es nicht ging: id → Grund.</param>
public sealed record ServiceReplyDto(ServiceStateDto? State = null, Dictionary<string, object?>? Facts = null, List<Dictionary<string, object?>>? Rows = null, Dictionary<string, string>? Failed = null);

public static partial class ServerServices
{
    public const string Prefix = "srv.";
    /// <summary>Zwischen den Teilen einer zusammengesetzten Kennung.</summary>
    public const char Join = '|';
    /// <summary>Größter Stand eines Dienstes. Der Agent kürzt vorher die längsten Tabellen und sagt dazu, wie viele Zeilen es wirklich sind.</summary>
    public const int MaxChars = 1_500_000, MaxRows = 5000;
    /// <summary>So viele Zeilen nimmt ein Auftrag auf einmal.</summary>
    public const int MaxIds = 500;
    /// <summary>So lange wartet der Agent bei einem Auftrag mit <see cref="ServiceOp.Long"/>, bevor er „läuft weiter“ antwortet.</summary>
    public const int LongSeconds = 20;

    /// <summary>Windows-Dienste, bei jedem Dienst gleich. Steht auf der Übersicht, nicht als eigener Unterreiter.</summary>
    public static readonly ServiceTable ServiceTable = new("services", "Dienste", "Keine Dienste gefunden.",
        [new("title", "Dienst"), new("name", "Kurzname", "mono"), new("state", "Stand", "badge"), new("start", "Starttyp"), Hide("run"), Tone]);

    /// <summary>Läufe von Aufträgen mit <see cref="ServiceOp.Long"/>, bei jedem Dienst gleich.</summary>
    public static readonly ServiceTable RunTable = new("runs", "Läufe", "Es läuft nichts.",
        [new("title", "Auftrag"), new("target", "Betrifft"), new("state", "Stand", "badge"), new("start", "Begonnen", "date"), new("end", "Fertig", "date"), new("size", "Größe", "bytes"), new("message", "Meldung", "lines"), new("path", "Ziel", "mono", true), new("by", "Durch", "", true), Hide("run"), Hide("instance"), Tone]);

    public static IReadOnlyList<ServiceTable> Common => [ServiceTable, RunTable];

    public static readonly IReadOnlyList<ServiceOp> ServiceOps =
    [
        new("service.start", "Starten", "M7 5l11 7-11 7z", "services") { When = "run=0", Many = false },
        new("service.restart", "Neu starten …", "M20 11a8 8 0 1 0-2.3 6.3M20 4v7h-7", "services") { When = "run=1", Many = false, Danger = true, Text = "Der Dienst ist für einige Sekunden weg. Wer ihn gerade benutzt, merkt das." , Ok = "Neu starten" },
        new("service.stop", "Stoppen …", "M6 6h12v12H6z", "services") { When = "run=1", Many = false, Danger = true, Text = "Bis der Dienst wieder läuft, geht hier nichts mehr.", Ok = "Stoppen" },
    ];

    /// <summary>Alle Dienste. Eigene Klasse, weil die Beschreibungen in mehreren Dateien stehen und deren Reihenfolge beim Laden nicht feststeht.</summary>
    public static IReadOnlyList<ServerService> All => Book.Items;
    private static class Book { public static readonly IReadOnlyList<ServerService> Items = [Dhcp, Dns, Files, Print, Rds, Mssql, Postgres, Mysql, Exchange, Web, Wsus, Ca, Cluster, Replica]; }

    /// <summary>Was Bastion ohne Agent über das Netz abfragt. Es steht auf der Seite des Netzwerkgeräts, nicht im Reiter „Serverrollen“.</summary>
    public static IReadOnlyList<ServerService> Remote => [Vmware];

    public static ServerService? Find(string? key) => All.FirstOrDefault(s => s.Key == key);
    /// <summary>Auch das, was nicht der Agent des Servers selbst kennt, für Protokoll und Rechte.</summary>
    public static ServerService? FindAny(string? key) => Find(key) ?? Remote.FirstOrDefault(s => s.Key == key);
    public static ServerService? OfKind(string? kind) => kind is not null && kind.StartsWith(Prefix, StringComparison.Ordinal) ? Find(kind[Prefix.Length..]) : null;

    private static ServiceField Folder(string hint, string from = "") => new("folder", "Zielordner auf dem Server", "file", hint, true, From: from, Max: 300);

    private static ServiceChoice C(string key, string title) => new(key, title);
    private static AreaColumn Hide(string key) => new(key, "", "hidden");
    // Bewusst keine Felder: Beschreibungen in anderen Dateien könnten sie vorher brauchen.
    private static AreaColumn Tone => Hide("tone");
    private static AreaColumn Locked => Hide("locked");
    private static ServiceField Reason => new("reason", "Grund (freiwillig, steht im Protokoll)");

    /// <summary>Symbole der Aktionen, Pfade im Feld 24 × 24.</summary>
    private static class I
    {
        public const string Plus = "M12 5v14M5 12h14", Pen = "M4 20l1-5L16 4l4 4L9 19zM14 6l4 4", Bin = "M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3", Pin = "M9 4h6l-1 6 4 4H6l4-4zM12 14v6",
            Play = "M7 5l11 7-11 7z", Pause = "M8 5v14M16 5v14", Stop = "M6 6h12v12H6z", Again = "M20 11a8 8 0 1 0-2.3 6.3M20 4v7h-7", Lock = "M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3", Glass = "M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5",
            X = "M6 6l12 12M18 6L6 18", Ok = "M5 12.5l4.5 4.5L19 7", Broom = "M14 4l-4 8M7 12h8l2 8H5z", Copy = "M9 9h11v11H9zM5 15H4V4h11v1", Move = "M4 8h13l-3-3M20 16H7l3 3", Out = "M10 5H5v14h5M14 8l4 4-4 4M18 12H9", Msg = "M4 5h16v11H9l-5 4z",
            Camera = "M4 7h4l2-3h4l2 3h4v12H4zM12 16a3 3 0 1 0 0-6 3 3 0 0 0 0 6z", Load = "M12 4v11M7 10l5 5 5-5M5 20h14", Clock = "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2", Folder = "M3 6h7l2 2h9v11H3z", Page = "M6 3h9l4 4v14H6zM14 3v5h5", Swap = "M7 4v13l-3-3M17 20V7l3 3M7 17l3-3M17 7l-3 3", Back = "M9 7L4 12l5 5M4 12h10a6 6 0 0 1 6 6", Off = "M12 3v9M6.5 7a8 8 0 1 0 11 0";
    }
}
