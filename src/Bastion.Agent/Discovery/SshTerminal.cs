using System.Text;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using Renci.SshNet;

namespace Bastion.Agent.Discovery;

/// <summary>
/// Bedient die Eingabezeile eines Geräts wie ein Mensch (ab 0.87.0): Befehl schreiben, warten, bis die Eingabezeile wiederkommt, bei „-- More --“ weiterblättern.
/// Der Go-Agent macht es in unix/discovery/sshterminal.go genauso.
/// </summary>
internal sealed partial class SshTerminal : IDisposable
{
    public const uint Columns = 511, Rows = 1000;
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(20), Settle = TimeSpan.FromMilliseconds(700), Short = TimeSpan.FromMilliseconds(120), Tick = TimeSpan.FromMilliseconds(40);

    private readonly ShellStream _stream;
    private readonly StringBuilder _text = new();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private DateTime _last = DateTime.UtcNow;
    private int _received, _max = 256 * 1024;
    private bool _cut;
    private volatile bool _closed;
    /// <summary>Eingabezeile ohne ihr letztes Zeichen, denn das wechselt mit der Betriebsart (Switch&gt;, Switch#).</summary>
    private string _prompt = "";

    [GeneratedRegex(@"\x1b(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)|[()][A-Za-z0-9]|[=>78A-Zc])")] private static partial Regex Escapes();
    [GeneratedRegex(@"^\s*\S.{0,120}?[>#$%\]]\s?$")] private static partial Regex PromptPattern();
    [GeneratedRegex(@"(-+\s*\(?more\)?\s*-+|<-+\s*more\s*-+>|--\s*more\s*--.*|press any key to continue.*|press .{1,20} to continue.*|\(q\)uit.*|more: <space>.*|---- more ----)\s*$", RegexOptions.IgnoreCase)] private static partial Regex Pager();
    [GeneratedRegex(@"(user ?name|user|login|account)\s*:\s*$", RegexOptions.IgnoreCase)] private static partial Regex AsksUser();
    [GeneratedRegex(@"password\s*:\s*$", RegexOptions.IgnoreCase)] private static partial Regex AsksPassword();

    public SshTerminal(ShellStream stream)
    {
        _stream = stream;
        stream.DataReceived += (_, e) => Add(e.Data);
        stream.Closed += (_, _) => _closed = true;
        stream.ErrorOccurred += (_, _) => _closed = true;
    }

    public bool Closed => _closed;

    private void Add(byte[] data)
    {
        lock (_text)
        {
            var chars = new char[Encoding.UTF8.GetMaxCharCount(data.Length)];
            var n = _decoder.GetChars(data, 0, data.Length, chars, 0, false);
            _text.Append(chars, 0, n);
            _received += data.Length;
            // Was zu viel ist, fällt am Anfang der Ausgabe nicht auf, am Ende stünde sonst keine Eingabezeile mehr.
            if (_text.Length > _max + 8192) { _text.Remove(_max, _text.Length - _max - 4096); _cut = true; }
            _last = DateTime.UtcNow;
        }
    }

    private (string Text, TimeSpan Quiet) Now() { lock (_text) return (Clean(_text.ToString()), DateTime.UtcNow - _last); }
    private void Send(string text) { _stream.Write(text); _stream.Flush(); }
    private static string LastLine(string text) => text[(text.LastIndexOf('\n') + 1)..];

    /// <summary>Steuerzeichen weg. Ein Wagenrücklauf ohne neue Zeile überschreibt, was in der Zeile steht, so löschen Geräte ihr „-- More --“. Die Leerzeichen dahinter fallen weg.</summary>
    internal static string Clean(string raw)
    {
        var text = Escapes().Replace(raw, "").Replace("\0", "").Replace("\r\r\n", "\n").Replace("\r\n", "\n");
        if (text.IndexOfAny(['\r', '\b']) < 0) return text;
        var all = new StringBuilder(text.Length);
        foreach (var line in text.Split('\n'))
        {
            if (line.AsSpan().IndexOfAny('\r', '\b') < 0) { all.Append(line).Append('\n'); continue; }
            var shown = new StringBuilder();
            var at = 0;
            foreach (var c in line)
                switch (c)
                {
                    case '\r': at = 0; break;
                    case '\b': at = Math.Max(0, at - 1); break;
                    default: if (at < shown.Length) shown[at] = c; else shown.Append(c); at++; break;
                }
            all.Append(shown.ToString().TrimEnd(' ')).Append('\n');
        }
        return all.ToString(0, all.Length - 1);
    }

    /// <summary>Wartet die erste Eingabezeile ab. Manche Geräte fragen dabei noch einmal nach Benutzer und Kennwort.</summary>
    /// <returns>Was das Gerät von selbst geschrieben hat.</returns>
    public async Task<string> OpenAsync(SshAccess access, CancellationToken ct)
    {
        var until = DateTime.UtcNow + OpenLimit;
        var (asked, woken) = (0, false);
        while (DateTime.UtcNow < until && !_closed)
        {
            await Task.Delay(Tick, ct);
            var (text, quiet) = Now();
            if (quiet < Settle) continue;
            var line = LastLine(text).TrimEnd('\0');
            if (Pager().IsMatch(line)) { Send(" "); Touch(); }
            else if (asked < 4 && AsksPassword().IsMatch(line)) { asked++; Send((access.Password ?? "") + "\r"); Touch(); }
            else if (asked < 4 && AsksUser().IsMatch(line)) { asked++; Send(access.User + "\r"); Touch(); }
            else if (PromptPattern().IsMatch(line)) { _prompt = line.TrimEnd()[..^1]; return text; }
            else if (!woken && quiet > TimeSpan.FromSeconds(3)) { woken = true; Send("\r"); Touch(); }
        }
        return Now().Text;
    }

    private void Touch() { lock (_text) _last = DateTime.UtcNow; }

    public async Task<SshStepResult> RunAsync(string command, int max, CancellationToken ct)
    {
        lock (_text) { _text.Clear(); _received = 0; _max = max; _cut = false; _last = DateTime.UtcNow; }
        if (_closed) return new("", Error: SshRunner.Dropped);
        Send(command + "\r");
        var error = "";
        while (true)
        {
            try { await Task.Delay(Tick, ct); }
            catch (OperationCanceledException)
            {
                // Strg+C, damit der nächste Befehl nicht in der Ausgabe dieses landet.
                try { Send("\x03"); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                await Task.Delay(Settle, CancellationToken.None);
                error = "Der Befehl wurde nicht rechtzeitig fertig.";
                break;
            }
            var (_, quiet) = Now();
            if (_closed) { error = SshRunner.Dropped; break; }
            if (quiet < Short || _received == 0) continue;
            var line = Tail();
            if (Pager().IsMatch(line)) { Mark(); Send(" "); Touch(); continue; }
            if (AtPrompt(line) && (_prompt.Length > 0 || quiet >= Settle)) break;
        }
        var text = Now().Text;
        var lines = text.Split('\n').ToList();
        // Oben steht noch einmal der Befehl, unten die Eingabezeile.
        if (lines.Count > 0 && lines[0].Contains(command.Trim(), StringComparison.Ordinal)) lines.RemoveAt(0);
        if (lines.Count > 0 && AtPrompt(lines[^1])) lines.RemoveAt(lines.Count - 1);
        lines.RemoveAll(l => Pager().IsMatch(l) && l.Trim().Length < 80);
        return new(string.Join('\n', lines), Error: error.Length > 0 ? error : null, Truncated: _cut);
    }

    private bool AtPrompt(string line) => PromptPattern().IsMatch(line) && (_prompt.Length == 0 || line.TrimStart().StartsWith(_prompt.TrimStart(), StringComparison.Ordinal));

    /// <summary>Letzte Zeile, ohne bei jedem Blick die ganze Ausgabe aufzubereiten.</summary>
    private string Tail()
    {
        lock (_text)
        {
            var from = Math.Max(0, _text.Length - 2048);
            return LastLine(Clean(_text.ToString(from, _text.Length - from)));
        }
    }

    /// <summary>„-- More --“ aus der Ausgabe nehmen. Manche Geräte löschen es selbst, andere schreiben dahinter weiter.</summary>
    private void Mark()
    {
        lock (_text)
        {
            var from = Math.Max(0, _text.Length - 512);
            var tail = _text.ToString(from, _text.Length - from);
            var start = tail.LastIndexOf('\n') + 1;
            _text.Length = from + start;
        }
    }

    public void Dispose() => _stream.Dispose();
}
