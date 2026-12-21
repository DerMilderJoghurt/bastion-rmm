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

    // ---- Browser → Agent ----

    /// <summary>Browser hat ein Bild fertig gezeichnet (Flusssteuerung).</summary>
    public const byte FrameAck = 0x10;

    /// <summary>Mausbewegung: u16 x, u16 y in Bildschirmpixeln.</summary>
    public const byte MouseMove = 0x11;

    /// <summary>Maustaste: u8 Taste (0 links, 1 Mitte, 2 rechts), u8 gedrückt, u16 x, u16 y.</summary>
    public const byte MouseButton = 0x12;

    /// <summary>Mausrad: i16 vertikal, i16 horizontal (Einheiten wie Windows, 120 = eine Raste).</summary>
    public const byte MouseWheel = 0x13;

    /// <summary>Taste: u8 gedrückt, u8 Länge, ASCII-Code wie KeyboardEvent.code (z. B. "KeyA").</summary>
    public const byte Key = 0x14;

    /// <summary>Strg+Alt+Entf auslösen (Windows: Secure Attention Sequence über den Dienst).</summary>
    public const byte CtrlAltDel = 0x15;

    /// <summary>Einstellungen: u8 JPEG-Qualität (10–95), u8 maximale Bilder pro Sekunde (1–30).</summary>
    public const byte Settings = 0x16;

    /// <summary>Browser bittet um ein komplettes neues Bild.</summary>
    public const byte RefreshFull = 0x17;

    /// <summary>Kantenlänge der Kacheln für die Erkennung geänderter Bereiche.</summary>
    public const int TileSize = 64;
}
