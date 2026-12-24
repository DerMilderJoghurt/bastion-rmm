using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Background;

/// <summary>Verborgene Arbeitsfläche: liefert Bild und nimmt Eingaben an wie ein Bildschirm, dazu die Fenster und das Starten von Programmen.</summary>
internal interface IBackgroundDesktop : IScreenCapture, IInputInjector
{
    /// <summary>Offene Fenster, das vorderste zuerst.</summary>
    IReadOnlyList<BackgroundWindow> Windows();
    /// <summary>Wie schnell das vordere Fenster gerade Bilder liefert.</summary>
    BackgroundLoad Load { get; }
    void Activate(ulong id);
    void Close(ulong id);
    /// <summary>Startet ein Programm, dessen Datei schon am Gerät liegt. Wirft mit lesbarem Grund.</summary>
    void Start(BackgroundStart start);
}

/// <param name="Milliseconds">Dauer eines Bilds.</param>
/// <param name="Hung">Das Programm antwortet nicht, sein letztes Bild bleibt stehen.</param>
internal readonly record struct BackgroundLoad(int Milliseconds, bool Hung);

/// <summary>Fertig aufgelöster Start: Befehlszeile und Ordner. <paramref name="DeleteAfter"/> verschwindet, sobald das Programm beendet ist.</summary>
internal sealed record BackgroundStart(int Id, string CommandLine, string? Folder, string? DeleteAfter = null);

internal sealed record BackgroundStarted(int Id, string? Error);

/// <summary>Nachrichten nur zwischen Dienst und Helfer. Vom Browser nimmt der Dienst sie nicht an.</summary>
internal static class BackgroundPipe
{
    /// <summary>Dienst → Helfer: JSON <see cref="BackgroundStart"/>.</summary>
    public const byte Start = 0xF0;
    /// <summary>Helfer → Dienst: JSON <see cref="BackgroundStarted"/>.</summary>
    public const byte Started = 0xF1;
    /// <summary>Dienst → Helfer: Ein Betrachter ist neu dazugekommen, alles noch einmal schicken.</summary>
    public const byte Attach = 0xF2;

    public static bool FromBrowser(byte type) => type is RemoteDesktopProtocol.FrameAck or RemoteDesktopProtocol.MouseMove or RemoteDesktopProtocol.MouseButton
        or RemoteDesktopProtocol.MouseWheel or RemoteDesktopProtocol.Key or RemoteDesktopProtocol.Settings or RemoteDesktopProtocol.RefreshFull
        or RemoteDesktopProtocol.TypeText or BackgroundProtocol.ActivateWindow or BackgroundProtocol.CloseWindow;
}
