namespace Bastion.Agent.Platform;

/// <summary>
/// Merkt sich beim Auslesen, ob etwas nicht geantwortet hat (ab 0.80.1). „Nichts da“ und „keine Antwort“ sehen sonst gleich aus: Kurz nach dem Start
/// und beim Herunterfahren antwortet z. B. WMI nicht, und der Server hielte Leeres für den neuen Stand.
/// </summary>
internal static class Gaps
{
    private sealed class Mark { public volatile bool Set; }
    private static readonly AsyncLocal<Mark?> Current = new();

    /// <summary>Hier fehlt etwas, obwohl es das geben könnte. Was es auf dem Gerät gar nicht gibt, ist keine Lücke.</summary>
    public static void Note() { if (Current.Value is { } mark) mark.Set = true; }

    /// <summary>Im laufenden <see cref="Watch{T}"/> fehlt schon etwas.</summary>
    public static bool Noted => Current.Value is { Set: true };

    public static (T Value, bool Gap) Watch<T>(Func<T> read)
    {
        var (outer, mark) = (Current.Value, new Mark());
        Current.Value = mark;
        try { return (read(), mark.Set); }
        finally
        {
            Current.Value = outer;
            if (mark.Set && outer is not null) outer.Set = true;
        }
    }

    public static async Task<(T Value, bool Gap)> WatchAsync<T>(Func<Task<T>> read)
    {
        var mark = new Mark();
        Current.Value = mark; // gilt nur bis zum Ende dieser Methode
        return (await read(), mark.Set);
    }

    /// <summary>Beendet durch ein Signal, etwa beim Herunterfahren: Die Ausgabe ist womöglich nur halb da.</summary>
    public static bool Killed(int exitCode) => exitCode is > 128 or < 0;
}
