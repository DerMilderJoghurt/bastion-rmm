namespace Bastion.Shared.Contracts;

/// <summary>
/// Hintergrundmodus (ab Agent 0.74.0): Programme laufen als SYSTEM auf einer verborgenen Arbeitsfläche, der Benutzer am Gerät arbeitet weiter.
/// Bild und Eingaben gehen über dasselbe Protokoll wie die Fernwartung (<see cref="RemoteDesktopProtocol"/>), hier stehen nur die Ergänzungen.
/// Programme startet nie der Browser über das Relay, sondern der Server über <see cref="AgentActions.BackgroundRun"/>, damit jeder Start geprüft und protokolliert ist.
/// </summary>
public static class BackgroundProtocol
{
    // Agent → Browser
    /// <summary>Offene Fenster: JSON-Liste aus <see cref="BackgroundWindow"/>, das vorderste zuerst.</summary>
    public const byte Windows = 0x09;
    /// <summary>Es gibt kein Bild. Text mit dem Grund, danach endet die Sitzung.</summary>
    public const byte Failed = 0x0A;
    /// <summary>Fortschritt beim Laden eines Programms: JSON <see cref="BackgroundProgress"/>.</summary>
    public const byte Progress = 0x0B;

    /// <summary>Die Arbeitsfläche steht: JSON <see cref="BackgroundReady"/>.</summary>
    public const byte Ready = 0x0C;

    /// <summary>Tempo der Übertragung, höchstens einmal je Sekunde und nur bei Änderung: JSON <see cref="BackgroundSpeed"/> (ab Agent 0.75.0).</summary>
    public const byte Speed = 0x0D;

    /// <summary>„Tools aktualisieren“ läuft oder ist fertig: JSON <see cref="BackgroundRefresh"/> (ab Agent 0.78.0).</summary>
    public const byte Refresh = 0x0E;

    // Browser → Agent
    /// <summary>Fenster nach vorn holen: u64 Kennung.</summary>
    public const byte ActivateWindow = 0x21;
    /// <summary>Fenster schließen: u64 Kennung.</summary>
    public const byte CloseWindow = 0x22;
    /// <summary>Alle Programme schließen und den Hintergrundmodus beenden.</summary>
    public const byte End = 0x23;

    /// <summary>So lange bleiben die Programme nach einem Verbindungsabbruch offen.</summary>
    public static readonly TimeSpan KeepOpen = TimeSpan.FromMinutes(10);

    public const string NirSoftReferer = "https://www.nirsoft.net/";
}

/// <param name="Rate">Wie oft das Gerät in der letzten Sekunde ein Bild zusammengesetzt hat.</param>
/// <param name="Milliseconds">Wie lange das vordere Fenster zum Zeichnen braucht.</param>
/// <param name="Hung">Das Programm im Vordergrund antwortet nicht.</param>
public sealed record BackgroundSpeed(int Rate, int Milliseconds, bool Hung);

/// <param name="Blank">Das Fenster liefert kein Bild, z. B. weil es eine moderne Oberfläche zeichnet.</param>
public sealed record BackgroundWindow(ulong Id, string Title, string Program, bool Active, bool Minimized, bool Blank);

/// <param name="UploadFolder">Ordner für Dateien, die der Techniker zum Ausführen auf das Gerät kopiert.</param>
/// <param name="Loaded">Kennungen der Werkzeuge, die schon am Gerät liegen.</param>
public sealed record BackgroundReady(string UploadFolder, IReadOnlyList<string> Loaded);

/// <param name="State">loading, started oder failed.</param>
public sealed record BackgroundProgress(string Name, string State, string? Message = null, string? Id = null);

/// <summary>Was gestartet werden soll. Kennt der Server das Programm aus dem Katalog, stehen Adresse und Prüfsummen dabei.</summary>
/// <param name="Kind">builtin (Name in <paramref name="Target"/>), tool, command oder file.</param>
/// <param name="Target">builtin: Schlüssel, tool: Dateiname im Paket, command: Befehlszeile, file: Pfad am Gerät.</param>
/// <param name="Hashes">Erlaubte SHA-256 des Pakets, auch die älterer geprüfter Fassungen.</param>
/// <param name="Current">Davon die der neuesten Fassung; null = das Verzeichnis war nicht erreichbar (ab Agent 0.78.0, ältere kennen nur Hashes).</param>
/// <param name="RenewDays">Nach so vielen Tagen nach einer neueren Fassung sehen: 0 = bei jedem Start, <see cref="BackgroundLaunch.OnlyByHand"/> = nur per Knopf, null = 30.</param>
/// <param name="MicrosoftSigned">Statt der Prüfsumme genügt eine gültige Signatur von Microsoft.</param>
/// <param name="DeleteAfter">file: Datei löschen, sobald das Programm beendet ist.</param>
public sealed record BackgroundLaunch(string Kind, string Name, string Target, string? Arguments = null, bool Console = false, string? Id = null,
    string? Url = null, IReadOnlyList<string>? Hashes = null, bool MicrosoftSigned = false, string? Referer = null, bool DeleteAfter = false,
    IReadOnlyList<string>? Current = null, int? RenewDays = null)
{
    public const int OnlyByHand = -1;
}

/// <summary>Stand von „Tools aktualisieren“.</summary>
/// <param name="Name">Werkzeug, das gerade dran ist.</param>
public sealed record BackgroundRefresh(int Done, int Total, string? Name, bool Finished, IReadOnlyList<BackgroundRefreshed> Results);

/// <param name="State">updated, current, running (läuft gerade, übersprungen) oder failed.</param>
public sealed record BackgroundRefreshed(string Id, string Name, string State, string? Message = null);
