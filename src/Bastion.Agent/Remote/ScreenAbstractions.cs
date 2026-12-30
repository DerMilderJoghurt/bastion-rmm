namespace Bastion.Agent.Remote;

/// <summary>
/// Ein Bild des Bildschirms im Format BGRA (4 Bytes pro Pixel, Alpha wird ignoriert).
/// Der Puffer gehört der Bildquelle und wird beim nächsten Aufruf überschrieben.
/// </summary>
public readonly record struct ScreenFrame(byte[] Pixels, int Width, int Height, int Stride);

/// <summary>Liefert Bildschirminhalte. Wird immer vom selben Thread aufgerufen.</summary>
public interface IScreenCapture : IDisposable
{
    /// <summary>Nimmt den aktuellen Bildschirm auf. Wirft bei Fehlern, die Schleife versucht es später erneut.</summary>
    ScreenFrame Capture();

    /// <summary>Wird vor jeder Runde aufgerufen. Liefert true, wenn sich der Desktop gewechselt hat (z. B. Sperrbildschirm, UAC).</summary>
    bool SyncDesktop();

    /// <summary>Mauszeiger ins Bild zeichnen (Standard). Aus: nur der Zeiger im Browser ist zu sehen.</summary>
    bool DrawCursor { get; set; }
}

/// <summary>Spielt Maus- und Tastatureingaben auf dem Gerät ab. Wird vom selben Thread wie die Aufnahme aufgerufen.</summary>
public interface IInputInjector
{
    void MouseMove(int x, int y);
    void MouseButton(int button, bool down, int x, int y);
    void MouseWheel(int vertical, int horizontal);
    void Key(string code, bool down);

    /// <summary>Tippt Text als Unicode-Zeichen (unabhängig vom Tastaturlayout).</summary>
    void TypeText(string text) { }

    /// <summary>Tippt Text als echte Tastenanschläge nach dem Tastaturlayout des Geräts (z. B. für VM-Konsolen).</summary>
    void TypeKeys(string text) => TypeText(text);

    /// <summary>Sperrt das Gerät. Liefert false, wenn das nicht geht.</summary>
    bool LockScreen() => false;

    /// <summary>True, wenn das System seit dem letzten Aufruf Eingaben abgewiesen hat, weil sie ein anderes Programm sperrt.</summary>
    bool TakeRefused() => false;
}

/// <summary>
/// Sperrt Maus und Tastatur des Benutzers am Gerät. Die Sperre muss am Prozess hängen: Endet er, gleich aus welchem Grund, ist die Eingabe wieder
/// frei. Wird immer vom selben Thread wie <see cref="IInputInjector"/> aufgerufen.
/// </summary>
public interface IInputBlocker
{
    /// <summary>Sperrt oder erneuert die Sperre. Liefert den Grund, wenn es nicht geht.</summary>
    string? Block(bool renew);
    void Release();

    /// <summary>
    /// Der Desktop hat gewechselt (Sperrbildschirm, UAC, Strg+Alt+Entf). False = die Sperre soll fallen, weil der Benutzer am Gerät
    /// Strg+Alt+Entf gedrückt hat oder der Bildschirm gesperrt wurde.
    /// </summary>
    /// <param name="ownKeys">Der Techniker hat gerade selbst Strg+Alt+Entf ausgelöst.</param>
    bool KeepsAfterSwitch(bool ownKeys);
}

public sealed class NoInput : IInputInjector
{
    public void MouseMove(int x, int y) { }
    public void MouseButton(int button, bool down, int x, int y) { }
    public void MouseWheel(int vertical, int horizontal) { }
    public void Key(string code, bool down) { }
}

/// <summary>Monitore und Bildschirmauflösung. Optional, nicht jede Plattform kann das.</summary>
public interface IDisplayControl
{
    /// <summary>Monitore relativ zur linken oberen Ecke des Gesamtbilds, das <see cref="IScreenCapture.Capture"/> liefert.</summary>
    IReadOnlyList<Bastion.Shared.Contracts.RemoteMonitor> Monitors();

    bool CanChangeResolution { get; }
    IReadOnlyList<Bastion.Shared.Contracts.RemoteDisplayMode> Modes(int monitor);
    Bastion.Shared.Contracts.RemoteDisplayMode? CurrentMode(int monitor);

    /// <summary>Ändert die Auflösung nur für die laufende Sitzung (nicht dauerhaft).</summary>
    bool SetMode(int monitor, Bastion.Shared.Contracts.RemoteDisplayMode mode);

    /// <summary>Stellt alle geänderten Auflösungen wieder her.</summary>
    void RestoreModes();

    bool ResolutionChanged { get; }
}

/// <summary>Hintergrundbild und Animationen abschalten, am Ende zurückstellen.</summary>
public interface IDesktopTweaks
{
    bool Declutter();
    void Restore();
    bool Active { get; }
}

/// <summary>Text-Zwischenablage des Geräts.</summary>
public interface IClipboardAccess
{
    /// <summary>Zähler, der sich bei jeder Änderung der Zwischenablage ändert.</summary>
    long Sequence { get; }
    string? GetText();
    void SetText(string text);
}
