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

    /// <summary>
    /// Anfang jedes Skripts für PowerShell (ab 0.107.1): Was PowerShell selbst schreibt, kommt als UTF-8 an. Die Konsole behält ihre Codepage, denn Programme
    /// wie ipconfig schreiben immer in ihr. Mit UTF-8 als Codepage las PowerShell dort „Prim�res“, und das Zeichen war verloren.
    /// </summary>
    internal const string PowerShellOutput = "if ($env:OS -eq 'Windows_NT') { try { $u=New-Object Text.UTF8Encoding $false; $o=New-Object IO.StreamWriter ([Console]::OpenStandardOutput()),$u; $o.AutoFlush=$true; [Console]::SetOut($o); $o=New-Object IO.StreamWriter ([Console]::OpenStandardError()),$u; $o.AutoFlush=$true; [Console]::SetError($o) } catch { }; Remove-Variable u,o -ErrorAction SilentlyContinue } else { [Console]::OutputEncoding=[Text.Encoding]::UTF8 }";

    /// <summary>
    /// Andere Programme schreiben immer UTF-8, etwa winget und git. PowerShell liest sie dann in der Codepage der Konsole: „für“ wird „f├╝r“. Das lässt sich ohne Verlust zurückrechnen.
    /// Nur ├, ┬ und Ô mit passenden Folgezeichen, damit gezeichnete Rahmen heil bleiben.
    /// </summary>
    internal static string Repair(string text, Encoding? page = null)
    {
        if (text.IndexOfAny(Leads) < 0) return text;
        page ??= Page.Value;
        if (page is null) return text;
        var result = new StringBuilder(text.Length);
        var bytes = new byte[3];
        for (var i = 0; i < text.Length; i++)
        {
            var length = text[i] is 'Ô' or 'Γ' ? 3 : text[i] is '├' or '┬' ? 2 : 0;
            if (length > 0 && i + length <= text.Length && Fits(text.AsSpan(i, length))) { result.Append(System.Text.Encoding.UTF8.GetString(bytes, 0, length)); i += length - 1; }
            else result.Append(text[i]);
        }
        return result.ToString();

        bool Fits(ReadOnlySpan<char> part)
        {
            Span<byte> one = stackalloc byte[4];
            for (var n = 0; n < part.Length; n++)
            {
                if (part[n] < 0x80 || char.IsSurrogate(part[n]) || page.GetBytes(part.Slice(n, 1), one) != 1 || page.GetString(one[..1]) is not [var back] || back != part[n]) return false;
                bytes[n] = one[0];
            }
            return bytes.AsSpan(1, part.Length - 1).IndexOfAnyExceptInRange((byte)0x80, (byte)0xBF) < 0;
        }
    }
    private static readonly char[] Leads = ['├', '┬', 'Ô', 'Γ'];
    private static readonly Lazy<Encoding?> Page = new(() => { try { return CodePagesEncodingProvider.Instance.GetEncoding(OperatingSystem.IsWindows() ? (int)GetOEMCP() : 850); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; } });
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetOEMCP();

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
