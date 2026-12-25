using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Sensors;

/// <summary>
/// Ergebnisse, die der Server noch nicht hat. Sie stehen auch in einer Datei: Ist der Server nicht erreichbar, gehen sie bei einem Neustart nicht verloren.
/// </summary>
internal sealed class CheckResults(string file)
{
    /// <summary>Bei einem Check je Minute gut drei Tage. Danach fallen die ältesten weg.</summary>
    public const int Capacity = 5000;
    public const int Batch = 200;
    private readonly Lock _lock = new();
    private readonly LinkedList<CheckResultDto> _waiting = new();
    /// <summary>Zeilen in der Datei, auch schon abgeschickte.</summary>
    private int _lines;

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(file)) return;
                foreach (var line in File.ReadLines(file))
                {
                    _lines++;
                    try { if (JsonSerializer.Deserialize<CheckResultDto>(line) is { Values: not null } result) _waiting.AddLast(result); }
                    catch (JsonException) { } // Beim Ausschalten mitten in der Zeile abgebrochen.
                }
                while (_waiting.Count > Capacity) _waiting.RemoveFirst();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Add(CheckResultDto result)
    {
        lock (_lock)
        {
            _waiting.AddLast(result);
            if (_waiting.Count > Capacity) _waiting.RemoveFirst();
            try
            {
                if (_lines >= Capacity * 2) Write();
                else { File.AppendAllText(file, JsonSerializer.Serialize(result) + "\n"); _lines++; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public IReadOnlyList<CheckResultDto> Next() { lock (_lock) return _waiting.Take(Batch).ToList(); }
    public int Count { get { lock (_lock) return _waiting.Count; } }

    /// <summary>Der Server hat sie.</summary>
    public void Done(IReadOnlyList<CheckResultDto> sent)
    {
        lock (_lock)
        {
            // Inzwischen kann vorne etwas weggefallen sein.
            foreach (var result in sent) if (ReferenceEquals(_waiting.First?.Value, result)) _waiting.RemoveFirst();
            if (_waiting.Count > 0 && _lines < Capacity * 2) return;
            try { Write(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Write()
    {
        if (_waiting.Count == 0) File.Delete(file);
        else
        {
            File.WriteAllLines(file + ".tmp", _waiting.Select(r => JsonSerializer.Serialize(r)));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        _lines = _waiting.Count;
    }
}
