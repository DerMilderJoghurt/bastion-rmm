using System.Text.RegularExpressions;

namespace Bastion.Server.Remote;

/// <summary>
/// Seiten im Tunnel laufen im Fenster von Bastion in einem Rahmen. Manche Oberflächen prüfen das mit <c>window.top !== window.self</c> und
/// lassen dann Kopfleiste und Inhalt weg (WatchGuard Firebox) oder brechen ab, weil sie <c>top.location</c> nicht lesen dürfen.
/// <c>window.parent</c> ersetzt der Shim, <c>window.top</c> lässt sich im Browser nicht ersetzen. Deshalb bekommt es hier in Skripten einen
/// anderen Namen: <see cref="Name"/> ist die oberste Seite des Geräts.
/// <para>
/// Viele Skripte haben eigene Eigenschaften „top“ (Abstand von oben). Umbenannt wird darum nur, was eindeutig das Fenster meint.
/// </para>
/// </summary>
public static partial class TunnelFrame
{
    /// <summary>Eigenschaft am Fenster, die der Shim anlegt.</summary>
    internal const string Name = "__bastionTop";

    private const int Limit = 3000;

    // window.top, window["top"], window.parent.top
    [GeneratedRegex("""\bwindow\s*(?:\.\s*parent\s*)?(?:\.\s*top\b(?!\$)|\[\s*(?:"top"|'top')\s*\])""", RegexOptions.None, Limit)]
    private static partial Regex WindowTop();
    // self.top.location, parent.top.document. „self“ ist oft ein eigenes Objekt, deshalb nur mit etwas, das es bloß am Fenster gibt.
    [GeneratedRegex("""(?<![\w$.])(?:self|parent)\s*\.\s*top(?=\s*\.\s*(?:location|document|frames|window)\b)""", RegexOptions.None, Limit)]
    private static partial Regex SelfTop();
    // top.location, top.document
    [GeneratedRegex("""(?<![\w$.\-/])top(?=\s*\.\s*(?:location|document|frames|window|self|parent|postMessage)\b)""", RegexOptions.None, Limit)]
    private static partial Regex BareTop();
    // top !== self, top != window.self
    [GeneratedRegex("""(?<![\w$.\-/])top(?=\s*[!=]==?\s*(?:window\s*\.\s*)?(?:window|self|parent|this)\b(?!\s*[.\[($]))""", RegexOptions.None, Limit)]
    private static partial Regex TopFirst();
    // self !== top, window.self != top
    [GeneratedRegex("""(?<![\w$.])((?:window\s*\.\s*)?(?:window|self|parent|this)\s*[!=]==?\s*)top\b(?!\s*[.\[($])""", RegexOptions.None, Limit)]
    private static partial Regex TopLast();
    // Verkleinert: e.top !== e.self, e.top !== e
    [GeneratedRegex("""(?<![\w$.])([\w$]+)\.top(?=\s*[!=]==?\s*\1(?:\.(?:self|window))?(?![\w$])(?!\s*[.\[(]))""", RegexOptions.None, Limit)]
    private static partial Regex ShortFirst();
    // e.self !== e.top, e !== e.top
    [GeneratedRegex("""(?<![\w$.])([\w$]+)((?:\.(?:self|window))?\s*[!=]==?\s*)\1\.top\b(?!\s*[.\[($])""", RegexOptions.None, Limit)]
    private static partial Regex ShortLast();

    internal static string Rewrite(string script)
    {
        if (!script.Contains("top", StringComparison.Ordinal)) return script;
        try
        {
            var text = WindowTop().Replace(script, "window." + Name);
            text = SelfTop().Replace(text, "window." + Name);
            text = BareTop().Replace(text, "window." + Name);
            text = TopFirst().Replace(text, "window." + Name);
            text = TopLast().Replace(text, "$1window." + Name);
            text = ShortFirst().Replace(text, "$1." + Name);
            return ShortLast().Replace(text, "$1$2$1." + Name);
        }
        catch (RegexMatchTimeoutException) { return script; }
    }

    [GeneratedRegex("""^(?:text|application)/(?:x-)?(?:javascript|ecmascript)$""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptType();

    /// <summary>Skripte, auch wenn eine Seite sie per XMLHttpRequest holt und selbst ausführt (jQuery).</summary>
    internal static bool IsScript(string fetchDest, string? contentType)
        => fetchDest == "script" || fetchDest is not ("worker" or "sharedworker" or "serviceworker") && contentType is not null
            && ScriptType().IsMatch(contentType.Split(';')[0].Trim());
}
