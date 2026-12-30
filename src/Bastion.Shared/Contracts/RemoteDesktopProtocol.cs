namespace Bastion.Shared.Contracts;

/// <summary>
/// Binärprotokoll der Bildschirm-Fernwartung zwischen Browser und Sitzungs-Helfer. Jede WebSocket-Nachricht
/// ist genau eine Nachricht: erstes Byte = Typ, danach Little-Endian-Felder. Der Server reicht die Bytes nur durch.
/// Das Gegenstück im Browser steht in wwwroot/js/remote.js.
/// </summary>
public static class RemoteDesktopProtocol
{
    // ---- Agent → Browser ----

    /// <summary>Bildschirmgröße: u16 Breite, u16 Höhe. Kommt zu Beginn und bei jeder Änderung.</summary>
    public const byte ScreenInfo = 0x01;

    /// <summary>Bildteile: u16 Anzahl, je Teil u16 x, u16 y, u16 w, u16 h, u32 Länge, JPEG-Bytes.</summary>
    public const byte Frame = 0x02;

    /// <summary>Statusmeldung als UTF-8-Text, z. B. "Kein Bildschirm verfügbar".</summary>
    public const byte Status = 0x03;

    /// <summary>Zwischenablage des Geräts hat sich geändert: UTF-8-Text. Nur nach <see cref="ClipboardSync"/>.</summary>
    public const byte Clipboard = 0x04;

    /// <summary>
    /// Anzeige-Infos als UTF-8-JSON (<see cref="RemoteDisplayInfo"/>): Monitore, Bildschirmauflösungen,
    /// gewählte Werte und was das Gerät kann. Kommt vom Helfer zu Beginn und nach Änderungen.
    /// </summary>
    public const byte DisplayInfo = 0x05;

    /// <summary>Sitzungen auf dem Gerät als UTF-8-JSON (<see cref="RemoteSessionList"/>). Kommt vom Dienst.</summary>
    public const byte Sessions = 0x06;

    /// <summary>
    /// Videobild: u8 Codec (<see cref="RemoteVideoCodec"/>), u8 Flags (Bit 0 = Schlüsselbild), u16 Breite, u16 Höhe,
    /// danach der Bitstrom eines Bildes (H.264 als Annex B, VP9/AV1 als einzelnes Bild). Wird wie
    /// <see cref="Frame"/> mit <see cref="FrameAck"/> bestätigt.
    /// </summary>
    public const byte VideoFrame = 0x07;

    /// <summary>Kurzer Hinweis als UTF-8-Text (Browser zeigt ihn kurz an, das Bild bleibt sichtbar).</summary>
    public const byte Notice = 0x08;

    /// <summary>
    /// Eingabe am Gerät: u8 Zustand (<see cref="InputLockFree"/>, <see cref="InputLockOn"/>), danach optional der Grund als UTF-8-Text.
    /// Kommt nur, wenn das Gerät Maus und Tastatur des Benutzers sperren kann. Solange gesperrt ist, kommt die Nachricht alle paar
    /// Sekunden, und der Browser antwortet mit <see cref="InputLock"/> und <see cref="InputLockAlive"/>. Bleibt die Antwort aus, gibt
    /// der Agent die Eingabe von selbst frei.
    /// </summary>
    public const byte InputLockState = 0x09;

    public const byte InputLockFree = 1, InputLockOn = 2;

    /// <summary>Aufnahme: u8 1 = der Hinweis am Gerät steht, der Browser darf anfangen, 0 = Hinweis ist weg.</summary>
    public const byte RecordState = 0x0A;

    // ---- Beide Richtungen: Ende-zu-Ende-Verschlüsselung (ab Agent 0.107.0), siehe docs/FERNWARTUNG-VERSCHLUESSELUNG.md ----

    /// <summary>Schlüsselaustausch als UTF-8-JSON. Kommt vor allem anderen, wenn <see cref="RemoteDesktopRequest.Sealed"/> gesetzt ist.</summary>
    public const byte Handshake = 0x7E;

    /// <summary>Verschlüsselte Nachricht: u64 Zähler, danach AES-256-GCM über die eigentliche Nachricht samt Typ.</summary>
    public const byte Sealed = 0x7F;

    // ---- Browser → Agent ----

    /// <summary>Browser hat ein Bild fertig gezeichnet (Flusssteuerung).</summary>
    public const byte FrameAck = 0x10;

    /// <summary>Mausbewegung: i16 x, i16 y in Bildpixeln (außerhalb des Bildes = Nachbarmonitor beim Ziehen).</summary>
    public const byte MouseMove = 0x11;

    /// <summary>Maustaste: u8 Taste (0 links, 1 Mitte, 2 rechts), u8 gedrückt, i16 x, i16 y.</summary>
    public const byte MouseButton = 0x12;

    /// <summary>Mausrad: i16 vertikal, i16 horizontal (Einheiten wie Windows, 120 = eine Raste).</summary>
    public const byte MouseWheel = 0x13;

    /// <summary>Taste: u8 gedrückt, u8 Länge, ASCII-Code wie KeyboardEvent.code (z. B. "KeyA").</summary>
    public const byte Key = 0x14;

    /// <summary>Strg+Alt+Entf auslösen (Windows: Secure Attention Sequence über den Dienst).</summary>
    public const byte CtrlAltDel = 0x15;

    /// <summary>
    /// Einstellungen: u8 JPEG-Qualität (10–95), u8 maximale Bilder pro Sekunde (1–90),
    /// optional u16 maximale Bildhöhe für die Übertragung (0 = Originalgröße),
    /// optional u8 Codec (<see cref="RemoteVideoCodec"/>), u16 Bitrate in 100 kbit/s (0 = automatisch)
    /// und u8 Schalter (<see cref="SettingsHideCursor"/>).
    /// </summary>
    public const byte Settings = 0x16;

    /// <summary>Schalter in Settings[8]: Mauszeiger des Geräts nicht ins Bild zeichnen (am Gerät bleibt er sichtbar).</summary>
    public const byte SettingsHideCursor = 0x01;

    /// <summary>Browser bittet um ein komplettes neues Bild.</summary>
    public const byte RefreshFull = 0x17;

    /// <summary>Zwischenablage des Geräts setzen: UTF-8-Text.</summary>
    public const byte ClipboardSet = 0x18;

    /// <summary>Text auf dem Gerät eintippen (Unicode, unabhängig vom Tastaturlayout): UTF-8-Text.</summary>
    public const byte TypeText = 0x19;

    /// <summary>Monitor wählen: i8 Index, -1 = alle Monitore.</summary>
    public const byte SelectMonitor = 0x1A;

    /// <summary>Bildschirmauflösung am Gerät setzen: u16 Breite, u16 Höhe, u16 Hz. 0/0/0 = zurück zum Original.</summary>
    public const byte SetResolution = 0x1B;

    /// <summary>Desktop entschlacken (Hintergrundbild und Animationen aus): u8 an/aus. Am Ende wird zurückgestellt.</summary>
    public const byte Declutter = 0x1C;

    /// <summary>Sitzung wählen (Dienst startet den Helfer dort neu): u32 Sitzungs-ID, 0xFFFFFFFF = aktive Konsole.</summary>
    public const byte SelectSession = 0x1D;

    /// <summary>Zwischenablage vom Gerät an den Browser schicken: u8 an/aus.</summary>
    public const byte ClipboardSync = 0x1E;

    /// <summary>Gerät sperren (Windows: LockWorkStation, Win+L lässt sich nicht per Eingabe auslösen).</summary>
    public const byte LockScreen = 0x1F;

    /// <summary>
    /// Text als echte Tastenanschläge tippen (Scancodes nach dem Tastaturlayout des Geräts, mit Umschalt/AltGr):
    /// UTF-8-Text. Für Fenster, die keine Unicode-Eingaben annehmen, z. B. eine Hyper-V-Konsole (vmconnect).
    /// </summary>
    public const byte TypeKeys = 0x20;

    /// <summary>Maus und Tastatur am Gerät für den Benutzer sperren: u8 0 = freigeben, 1 = sperren, 2 = Antwort auf <see cref="InputLockState"/>.</summary>
    public const byte InputLock = 0x21;

    public const byte InputLockAlive = 2;

    /// <summary>Der Techniker nimmt den Bildschirm auf: u8 an/aus. Der Benutzer am Gerät sieht so lange einen Hinweis.</summary>
    public const byte Record = 0x22;

    /// <summary>Höchstlänge für Text, der als Tastenanschläge getippt wird (Zeichen).</summary>
    public const int MaxTypeKeysChars = 10_000;

    /// <summary>Höchstlänge für Zwischenablage und getippten Text (Zeichen).</summary>
    public const int MaxClipboardChars = 256 * 1024;

    /// <summary>Nachrichten, die ein Betrachter ohne Steuerrecht schicken darf.</summary>
    public static bool IsViewOnlyAllowed(byte type)
        => type is FrameAck or Settings or RefreshFull or SelectMonitor or SelectSession or Record;

    /// <summary>Kantenlänge der Kacheln für die Erkennung geänderter Bereiche.</summary>
    public const int TileSize = 64;
}

/// <summary>Bildformate der Fernwartung. Die Zahl steht im Protokoll, der Name in <see cref="RemoteDisplayInfo"/>.</summary>
public static class RemoteVideoCodec
{
    public const byte Jpeg = 1;
    public const byte H264 = 2;
    public const byte Vp9 = 3;
    public const byte Av1 = 4;

    public static string Name(byte codec) => codec switch
    {
        H264 => "h264",
        Vp9 => "vp9",
        Av1 => "av1",
        _ => "jpeg",
    };

    public static byte FromName(string? name) => name switch
    {
        "h264" => H264,
        "vp9" => Vp9,
        "av1" => Av1,
        _ => Jpeg,
    };

    /// <summary>Höchste einstellbare Bitrate (kbit/s).</summary>
    public const int MaxKbps = 50_000;
}

/// <summary>Ein Monitor, Koordinaten relativ zur linken oberen Ecke des gesamten (virtuellen) Bildschirms.</summary>
/// <param name="Index">Der Platz in der Liste. Kommt ein Monitor dazu, kann er sich verschieben.</param>
/// <param name="Id">Bleibt gleich, solange der Monitor angeschlossen ist (ab Agent 0.88.0).</param>
public sealed record RemoteMonitor(int Index, string Name, int X, int Y, int Width, int Height, bool Primary, string? Id = null);

/// <summary>Eine mögliche Bildschirmauflösung am Gerät.</summary>
public sealed record RemoteDisplayMode(int Width, int Height, int Hz);

/// <summary>Anzeige-Infos vom Helfer an den Browser.</summary>
public sealed record RemoteDisplayInfo(
    IReadOnlyList<RemoteMonitor> Monitors,
    int Monitor,
    IReadOnlyList<RemoteDisplayMode> Modes,
    RemoteDisplayMode? CurrentMode,
    bool ResolutionChanged,
    bool CanChangeResolution,
    bool CanDeclutter,
    bool Decluttered,
    bool CanClipboard,
    bool CanLock,
    IReadOnlyList<string>? Codecs = null,
    string Codec = "jpeg",
    int BitrateKbps = 0);

/// <summary>Eine Windows-Sitzung (Konsole oder Remotedesktop).</summary>
public sealed record RemoteSessionEntry(uint Id, string Name, string User, string State, bool Console);

public sealed record RemoteSessionList(IReadOnlyList<RemoteSessionEntry> Sessions, uint? Current);
