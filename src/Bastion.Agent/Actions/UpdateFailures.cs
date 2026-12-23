using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Merkt sich fehlgeschlagene Updates über einen Neustart hinweg (ab 0.67.1). Klappt eines später, fällt es heraus.</summary>
internal sealed class UpdateFailures(string file)
{
    private readonly Lock _gate = new();
    private List<FailedUpdateDto>? _list;

    public List<FailedUpdateDto> List() { lock (_gate) return [.. Load()]; }

    /// <param name="error">null = hat geklappt.</param>
    public void Record(string id, string title, string? source, string? version, string? error)
    {
        lock (_gate)
        {
            var list = Load();
            var removed = list.RemoveAll(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (error is null && removed == 0) return;
            if (error is not null) list.Insert(0, new FailedUpdateDto(id, title, source, version, DateTimeOffset.UtcNow, error.Length > 400 ? error[..400] + " …" : error));
            list.RemoveAll(f => f.Date < DateTimeOffset.UtcNow - FailedUpdates.Retention);
            if (list.Count > FailedUpdates.Max) list.RemoveRange(FailedUpdates.Max, list.Count - FailedUpdates.Max);
            try { File.WriteAllText(file, JsonSerializer.Serialize(list)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private List<FailedUpdateDto> Load()
    {
        if (_list is not null) return _list;
        try { if (File.Exists(file)) _list = JsonSerializer.Deserialize<List<FailedUpdateDto>>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return _list ??= [];
    }
}
