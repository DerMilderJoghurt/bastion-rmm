using System.Diagnostics;
using System.Text;

namespace Bastion.Agent.Actions;

/// <summary>
/// Mitlaufende Konsolenausgabe eines Auftrags (ab 0.60.0): behält das Ende, höchstens max Zeichen. Wie in einer Konsole
/// überschreibt ein Wagenrücklauf die Zeile, Fortschrittsanzeigen („Lese Datenbank … 45%“) stehen also nur einmal da.
/// </summary>
public sealed class OutputLog(int max = 24_000)
{
    private readonly StringBuilder _text = new();
    private bool _return;
    /// <summary>Bekommt jedes neue Stück Ausgabe, um den laufenden Schritt daraus abzulesen.</summary>
    public Action<string>? Watch { get; set; }

    public void Clear() { lock (_text) { _text.Clear(); _return = false; } }
    public void Add(string text)
    {
        Append(text);
        Watch?.Invoke(text);
    }
    private void Append(string text)
    {
        lock (_text)
        {
            foreach (var c in InstallJobs.StripControl(text))
            {
                if (c == '\r') { _return = true; continue; }
                if (_return && c != '\n')
                {
                    var start = _text.Length;
                    while (start > 0 && _text[start - 1] != '\n') start--;
                    _text.Length = start;
                }
                _return = false;
                _text.Append(c);
            }
            if (_text.Length > max) _text.Remove(0, _text.Length - max);
        }
    }
    /// <summary>Hängt eine eigene Zeile an, auch wenn die Ausgabe davor nicht mit einem Zeilenende aufhört.</summary>
    public void Line(string line)
    {
        lock (_text) Append((_text.Length > 0 && _text[^1] != '\n' ? "\n" : "") + line + "\n");
        // Außerhalb der Sperre: Wer mitliest, nimmt eigene Sperren.
        Watch?.Invoke("\n" + line + "\n");
    }
    public override string ToString()
    {
        lock (_text) return string.Join('\n', _text.ToString().Split('\n').Where(l => !InstallJobs.IsSpinner(l)));
    }

    /// <summary>Startet ein Programm und schreibt seine Ausgabe sofort mit. Gibt Exit-Code und gesamte Ausgabe zurück.</summary>
    public async Task<(int Code, string Output)> RunAsync(ProcessStartInfo psi, TimeSpan timeout)
    {
        psi.RedirectStandardOutput = psi.RedirectStandardError = psi.RedirectStandardInput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.UTF8;
        var all = new OutputLog();
        async Task Pump(StreamReader reader)
        {
            var buffer = new char[4096];
            int n;
            while ((n = await reader.ReadAsync(buffer)) > 0)
            {
                var text = new string(buffer, 0, n);
                Add(text);
                all.Add(text);
            }
        }
        using var p = VerboseLog.Start(psi)!;
        p.StandardInput.Close();
        var pumps = Task.WhenAll(Pump(p.StandardOutput), Pump(p.StandardError));
        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            Line("[fehler] Zeitüberschreitung");
            return (-1, "Zeitüberschreitung");
        }
        // Ein Dienst, den das Paket neu startet, kann die Ausgabe offen halten.
        await Task.WhenAny(pumps, Task.Delay(TimeSpan.FromSeconds(5)));
        return (p.ExitCode, all.ToString());
    }
}
