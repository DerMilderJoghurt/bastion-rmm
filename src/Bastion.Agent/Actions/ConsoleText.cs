using System.Text;

namespace Bastion.Agent.Actions;

/// <summary>
/// Liest Konsolenausgaben (ab 0.106.0): UTF-8, und was darin nicht gültig ist, als Zeichen der alten Zeichensätze. Alte Windows-Programme wie msiexec
/// schreiben Umlaute noch so, ohne das stünde dort „ung�ltig“. Auch ein Zeichen, das auf zwei Stücke verteilt ankommt, bleibt heil.
/// </summary>
internal sealed class ConsoleText : DecoderFallback
{
    public static readonly Encoding Encoding = Encoding.GetEncoding("utf-8", EncoderFallback.ReplacementFallback, new ConsoleText());

    /// <summary>0x80 bis 0x9F sind in der alten Konsole (Codepage 850) Buchstaben, in Windows-1252 nur Satzzeichen, die in solchen Ausgaben kaum vorkommen.</summary>
    private const string Console = "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜø£Ø×ƒ";

    internal static char Of(byte b) => b switch { >= 0x80 and < 0xA0 => Console[b - 0x80], 0xE1 => 'ß', _ => (char)b };

    public override int MaxCharCount => 4;
    public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

    private sealed class Buffer : DecoderFallbackBuffer
    {
        private byte[] _bytes = [];
        private int _next;
        public override int Remaining => _bytes.Length - _next;
        public override bool Fallback(byte[] bytesUnknown, int index) { (_bytes, _next) = ([.. bytesUnknown], 0); return _bytes.Length > 0; }
        public override char GetNextChar() => _next < _bytes.Length ? Of(_bytes[_next++]) : '\0';
        public override bool MovePrevious() { if (_next == 0) return false; _next--; return true; }
        public override void Reset() => (_bytes, _next) = ([], 0);
    }
}
