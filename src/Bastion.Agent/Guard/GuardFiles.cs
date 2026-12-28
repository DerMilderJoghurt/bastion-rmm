using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Guard;

/// <param name="Until">null = bis jemand den Wächter fortsetzt.</param>
public sealed record GuardPause(DateTimeOffset? Until, string? By);

/// <summary>Der Agent ist ordentlich zu Ende gegangen. <paramref name="Why"/> ist eine der Konstanten hier.</summary>
public sealed record GuardEnd(DateTimeOffset Utc, string Why)
{
    /// <summary>Jemand hat den Dienst beendet.</summary>
    public const string Stop = "stop";
    public const string Shutdown = "shutdown";
    /// <summary>Er kommt gleich wieder, etwa nach einem Update.</summary>
    public const string Restart = "restart";
    /// <summary>Der Wächter hat eingegriffen und es schon notiert.</summary>
    public const string Guard = "guard";
}

/// <summary>Lebenszeichen des Agents. <paramref name="Beat"/> steigt, solange die Verbindung zum Server vorankommt.</summary>
public sealed record GuardAlive(int Pid, long Beat, DateTimeOffset Utc);

/// <summary>Ordner „guard“ im Datenordner (ab 0.88.0). Darüber verständigen sich Agent und Wächter, sie sind zwei Prozesse.</summary>
public sealed class GuardFiles(string dataDirectory)
{
    private const int MaxEvents = 50;
    private readonly string _folder = Path.Combine(dataDirectory, "guard");

    private string PauseFile => Path.Combine(_folder, "pause.json");
    private string EndFile => Path.Combine(_folder, "ended.json");
    private string AliveFile => Path.Combine(_folder, "alive.json");
    private string HangsFile => Path.Combine(_folder, "hangs.json");
    private string CrashFile => Path.Combine(_folder, "crash.txt");

    /// <summary>Der Agent wird gerade deinstalliert (AgentUninstaller und uninstall.ps1).</summary>
    public bool Uninstalling => File.Exists(Path.Combine(dataDirectory, "uninstalling"));
    /// <summary>Eine neue Version ist noch auf Probe, dann passt der Wächter des Updates auf.</summary>
    public bool Updating => File.Exists(Path.Combine(dataDirectory, "update", "probation.json"));

    public GuardPause? Pause(DateTimeOffset now) => Read<GuardPause>(PauseFile) is { } p && (p.Until is not { } until || until > now) ? p : null;
    public void SetPause(GuardPause? pause) { if (pause is null) Forget(PauseFile); else Write(PauseFile, pause); }

    public GuardEnd? End => Read<GuardEnd>(EndFile);
    public void SetEnd(string? why) { if (why is null) Forget(EndFile); else Write(EndFile, new GuardEnd(DateTimeOffset.UtcNow, why)); }

    public GuardAlive? Alive => Read<GuardAlive>(AliveFile);
    public void SetAlive(long beat) => Write(AliveFile, new GuardAlive(Environment.ProcessId, beat, DateTimeOffset.UtcNow));

    /// <summary>Wann der Agent in den letzten 24 Stunden stillstand.</summary>
    public IReadOnlyList<DateTimeOffset> Hangs(DateTimeOffset now) => [.. (Read<List<DateTimeOffset>>(HangsFile) ?? []).Where(t => t <= now && now - t < TimeSpan.FromHours(24))];
    public void AddHang(DateTimeOffset now) => Write(HangsFile, Hangs(now).Append(now).ToList());

    public void SetCrash(string text) { Directory.CreateDirectory(_folder); File.WriteAllText(CrashFile, text); }
    /// <summary>Die Fehlermeldung des letzten Absturzes, sie gilt nur einmal.</summary>
    public string? TakeCrash()
    {
        try
        {
            if (!File.Exists(CrashFile)) return null;
            var line = File.ReadLines(CrashFile).FirstOrDefault(l => l.Length > 0);
            File.Delete(CrashFile);
            return line;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Note(string reason, DateTimeOffset? since = null, string? detail = null)
    {
        var now = DateTimeOffset.UtcNow;
        detail = detail?.Replace("\0", "").Trim();
        Write(Path.Combine(_folder, $"event-{now.UtcTicks:x16}.json"), new GuardEventDto($"{now.UtcTicks:x}", now, reason, since, detail is { Length: > 500 } ? detail[..500] : detail is { Length: > 0 } ? detail : null));
        var files = Files();
        foreach (var old in files.Take(files.Count - MaxEvents)) File.Delete(old);
    }

    private List<string> Files() => Directory.Exists(_folder) ? [.. Directory.EnumerateFiles(_folder, "event-*.json").Order(StringComparer.Ordinal)] : [];

    /// <summary>Was der Server noch nicht hat. Nach dem Melden mit <see cref="Reported"/> wegräumen.</summary>
    public IReadOnlyList<GuardEventDto> Events() => [.. Files().Select(Read<GuardEventDto>).OfType<GuardEventDto>()];
    public void Reported(IReadOnlyList<GuardEventDto> events)
    {
        foreach (var file in Files()) if (Read<GuardEventDto>(file) is not { } e || events.Any(x => x.Id == e.Id)) File.Delete(file);
    }

    private static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Bei der ersten Installation gibt es den Ordner noch nicht, dann wirft File.Delete einen Fehler.</summary>
    private static void Forget(string file) { if (File.Exists(file)) File.Delete(file); }

    private void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(_folder);
        // Agent und Wächter schreiben dieselbe Datei nie zugleich, wohl aber liest der andere gerade.
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value));
        for (var i = 0; ; i++)
        {
            try { File.Move(temp, path, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 5) { Thread.Sleep(50); }
        }
    }
}
