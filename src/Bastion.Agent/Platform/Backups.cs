using System.Text.Json;

namespace Bastion.Agent.Platform;

/// <summary>
/// Was Bastion am Gerät löscht oder überschreibt, liegt vorher hier, damit es sich zurückholen lässt (ab 0.79.0): je Art ein Ordner im
/// Datenordner des Agents, den nur Administratoren und das System lesen dürfen.
/// </summary>
public static class Backups
{
    public sealed record Entry<T>(string Id, DateTimeOffset Utc, string By, T Data);

    internal const int Keep = 100;
    private static readonly Lock Gate = new();
    private static DateTimeOffset _last;
    internal static string? RootOverride { get; set; }
    private static string Folder(string kind) => Path.Combine(RootOverride ?? Path.Combine(AgentPaths.DefaultDataDirectory(), "backup"), kind);

    /// <summary>Wirft bei einem Schreibfehler: Ohne Sicherung wird nichts gelöscht.</summary>
    public static string Save<T>(string kind, string by, T data)
    {
        lock (Gate)
        {
            var folder = Directory.CreateDirectory(Folder(kind));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            // Die Kennung ist zugleich die Reihenfolge, sie zählt nur Millisekunden.
            var now = DateTimeOffset.UtcNow;
            _last = now > _last.AddMilliseconds(1) ? now : _last.AddMilliseconds(1);
            var entry = new Entry<T>(Guid.CreateVersion7(_last).ToString("N"), now, by, data);
            var path = Path.Combine(folder.FullName, entry.Id + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(entry, JsonSerializerOptions.Web));
            File.Move(path + ".tmp", path);
            foreach (var old in folder.GetFiles("*.json").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(Keep)) old.Delete();
            return entry.Id;
        }
    }

    /// <summary>Neueste zuerst. Eine beschädigte Datei fehlt einfach.</summary>
    public static List<Entry<T>> List<T>(string kind)
    {
        var folder = Folder(kind);
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, "*.json").OrderByDescending(f => f, StringComparer.Ordinal).Select(Read<T>).OfType<Entry<T>>().ToList();
    }

    public static Entry<T>? Find<T>(string kind, string id) => Guid.TryParseExact(id, "N", out var g) ? Read<T>(Path.Combine(Folder(kind), g.ToString("N") + ".json")) : null;

    public static void Remove(string kind, string id)
    {
        if (Guid.TryParseExact(id, "N", out var g)) File.Delete(Path.Combine(Folder(kind), g.ToString("N") + ".json"));
    }

    private static Entry<T>? Read<T>(string path)
    {
        try { return JsonSerializer.Deserialize<Entry<T>>(File.ReadAllText(path), JsonSerializerOptions.Web); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
