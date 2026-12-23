using System.Text.Json;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Liest große JSON-Dateien Eintrag für Eintrag. So bleibt der Speicherbedarf klein, auch wenn eine Datei entpackt mehrere hundert MB hat.</summary>
internal sealed class JsonItems(Stream stream)
{
    private const int MaxItem = 256 * 1024 * 1024;
    private byte[] _buffer = new byte[256 * 1024];
    private int _start, _end;
    private bool _final;
    private JsonReaderState _state;
    private string _name = "";

    private void Fill()
    {
        if (_final) throw new JsonException("Die Datei ist unvollständig.");
        if (_start > 0)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            (_end, _start) = (_end - _start, 0);
        }
        if (_end == _buffer.Length)
        {
            if (_buffer.Length >= MaxItem) throw new JsonException("Ein Eintrag ist zu groß.");
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
        var read = stream.Read(_buffer, _end, _buffer.Length - _end);
        if (read == 0) _final = true;
        _end += read;
    }

    private JsonTokenType Token()
    {
        while (true)
        {
            var reader = new Utf8JsonReader(_buffer.AsSpan(_start, _end - _start), _final, _state);
            if (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName) _name = reader.GetString() ?? "";
                _start += (int)reader.BytesConsumed;
                _state = reader.CurrentState;
                return reader.TokenType;
            }
            Fill();
        }
    }

    /// <summary>Der nächste ganze Wert, null am Ende der Liste. Gilt nur bis zum nächsten Aufruf.</summary>
    private ReadOnlyMemory<byte>? Value()
    {
        while (true)
        {
            var reader = new Utf8JsonReader(_buffer.AsSpan(_start, _end - _start), _final, _state);
            if (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.EndArray or JsonTokenType.EndObject)
                {
                    _start += (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    return null;
                }
                var from = (int)reader.TokenStartIndex;
                if (reader.TrySkip())
                {
                    var item = _buffer.AsMemory(_start + from, (int)reader.BytesConsumed - from);
                    _start += (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    return item;
                }
            }
            Fill();
        }
    }

    /// <summary>Alle Einträge des obersten Objekts mit ihrem Namen.</summary>
    public IEnumerable<(string Name, ReadOnlyMemory<byte> Value)> Members()
    {
        if (Token() != JsonTokenType.StartObject) throw new JsonException("Objekt erwartet.");
        while (Token() == JsonTokenType.PropertyName)
        {
            var name = _name;
            if (Value() is { } value) yield return (name, value);
        }
    }

    /// <summary>Einträge der genannten Liste im obersten Objekt. Was davor steht, geht an <paramref name="before"/>.</summary>
    public IEnumerable<ReadOnlyMemory<byte>> List(string property, Action<string, ReadOnlyMemory<byte>>? before = null)
    {
        if (Token() != JsonTokenType.StartObject) throw new JsonException("Objekt erwartet.");
        while (Token() == JsonTokenType.PropertyName)
        {
            var name = _name;
            if (name == property)
            {
                if (Token() != JsonTokenType.StartArray) throw new JsonException($"„{property}“ ist keine Liste.");
                while (Value() is { } item) yield return item;
                yield break;
            }
            if (Value() is { } value) before?.Invoke(name, value);
        }
    }
}
