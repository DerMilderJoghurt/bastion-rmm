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
}

/// <summary>Spielt Maus- und Tastatureingaben auf dem Gerät ab. Wird vom selben Thread wie die Aufnahme aufgerufen.</summary>
public interface IInputInjector
{
    void MouseMove(int x, int y);
    void MouseButton(int button, bool down, int x, int y);
    void MouseWheel(int vertical, int horizontal);
    void Key(string code, bool down);
}

public sealed class NoInput : IInputInjector
{
    public void MouseMove(int x, int y) { }
    public void MouseButton(int button, bool down, int x, int y) { }
    public void MouseWheel(int vertical, int horizontal) { }
    public void Key(string code, bool down) { }
}
