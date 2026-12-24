namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Wann sich ein Fenster der verborgenen Arbeitsfläche neu zeichnet (ab 0.70.1). Womit der Techniker gerade arbeitet, so oft es das Gerät
/// schafft. Fenster dahinter und solche, die sich nicht ändern, seltener. Alle Zeiten in Millisekunden.
/// </summary>
internal sealed class PaintPace
{
    /// <summary>So lange nach einer Eingabe gilt das vordere Fenster als in Bewegung.</summary>
    public const int Lively = 1000;
    private const int HungPause = 500, MaxPause = 2000;

    private long _ended = long.MinValue;
    private double _cost;
    private int _unchanged;
    private bool _hung;

    /// <summary>Dauer eines Bilds, geglättet.</summary>
    public double Cost => _cost;
    public bool Hung => _hung;

    /// <param name="front">Das Fenster liegt vorn oder hat die Eingabe.</param>
    /// <param name="sinceInput">Zeit seit der letzten Eingabe.</param>
    public bool Due(long now, bool front, long sinceInput) => _ended == long.MinValue || now - _ended >= Pause(front, sinceInput);

    internal long Pause(bool front, long sinceInput)
    {
        if (_hung) return HungPause;
        // Vorn darf das Zeichnen die Hälfte eines Kerns kosten, dahinter ein Fünftel.
        var load = _cost * (front ? 1 : 4);
        var calm = front ? sinceInput < Lively ? 0 : Math.Min(150, 25 * _unchanged) : Math.Min(1000, 120 * (1 + _unchanged));
        return (long)Math.Min(MaxPause, Math.Max(load, calm));
    }

    public void Done(long now, double cost, bool changed)
    {
        _cost = _cost == 0 ? cost : _cost * 0.7 + cost * 0.3;
        _unchanged = changed ? 0 : Math.Min(_unchanged + 1, 100);
        (_ended, _hung) = (now, false);
    }

    /// <summary>Das Programm hat nicht geantwortet, sein letztes Bild bleibt stehen.</summary>
    public void Failed(long now) => (_ended, _hung) = (now, true);

    /// <summary>Liegt ein Fenster ganz hinter einem anderen, braucht es kein neues Bild.</summary>
    public static bool Covered(TileRect window, IEnumerable<TileRect> above)
        => above.Any(a => a.X <= window.X && a.Y <= window.Y && a.X + a.Width >= window.X + window.Width && a.Y + a.Height >= window.Y + window.Height);

    /// <summary>Kopiert den sichtbaren Ausschnitt eines Fensterbilds in das Gesamtbild, je Bildpunkt vier Byte.</summary>
    /// <param name="target">Stelle im Gesamtbild, an der das Fenster steht. Darf über den Rand ragen.</param>
    /// <param name="x">Erster sichtbarer Bildpunkt im Fensterbild.</param>
    public static void Copy(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int x, int y, Span<byte> screen, int screenWidth, int screenHeight, TileRect target)
    {
        var left = Math.Max(0, target.X);
        var width = Math.Min(Math.Min(screenWidth, target.X + target.Width) - left, sourceWidth - x - (left - target.X));
        if (width <= 0) return;
        for (var row = Math.Max(0, target.Y); row < Math.Min(screenHeight, target.Y + target.Height); row++)
        {
            var from = y + row - target.Y;
            if (from >= sourceHeight) break;
            source.Slice((from * sourceWidth + x + left - target.X) * 4, width * 4).CopyTo(screen[((row * screenWidth + left) * 4)..]);
        }
    }
}
