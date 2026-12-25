namespace Bastion.Server.Remote;

/// <summary>
/// Sammelt die Dateien beim Hochladen ganzer Ordner, damit ein Ordner mit tausend Dateien nicht tausend Einträge im Activity Feed schreibt.
/// Je Eintrag höchstens <see cref="Most"/> Dateien, die ersten davon mit Namen.
/// </summary>
internal sealed class UploadLog
{
    public const int Most = 500;
    private const int Named = 20;
    private readonly Lock _gate = new();
    private readonly List<string> _names = [];
    private string _target = "";
    private int _count;

    /// <returns>Einen fertigen Eintrag, wenn er voll ist oder das Ziel wechselt.</returns>
    public string? Add(string target, string name)
    {
        lock (_gate)
        {
            var full = _count >= Most || _count > 0 && _target != target ? Done() : null;
            _target = target;
            _count++;
            if (_names.Count < Named) _names.Add(name);
            return full;
        }
    }

    /// <summary>Was bisher zusammenkam, null = nichts.</summary>
    public string? Take() { lock (_gate) return _count == 0 ? null : Done(); }

    private string Done()
    {
        var text = $"{_target} → {Text(_names, _count, "Dateien")}";
        _names.Clear();
        _count = 0;
        return text;
    }

    public static string Text(IReadOnlyList<string> names, int count, string what)
        => string.Join(", ", names.Take(Named)) + (count > Named ? $" … ({count} {what})" : "");
}
