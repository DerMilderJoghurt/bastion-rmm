using System.Collections.Concurrent;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Updates;

/// <summary>
/// Was auf den Geräten gerade installiert wird und was dort wartet (ab 0.80.0), so wie es die Agents ab 0.84.0 melden. Geführt wird die Warteschlange
/// am Gerät: Sie läuft weiter, wenn niemand zusieht oder die Verbindung fehlt. Hier steht nur der letzte Stand, damit ihn jede Seite zeigen kann.
/// </summary>
public sealed class InstallQueues
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<InstallJobDto>> _devices = new();

    public void Set(Guid agent, IReadOnlyList<InstallJobDto> jobs)
    {
        if (jobs.Count == 0) _devices.TryRemove(agent, out _); else _devices[agent] = [.. jobs.Take(200)];
    }

    public IReadOnlyList<InstallJobDto> Of(Guid agent) => _devices.GetValueOrDefault(agent) ?? [];

    private static bool Open(InstallJobDto j) => j.Status is "queued" or "running";

    /// <summary>Steht dieser Auftrag noch an? Dann ist er nicht verloren, auch wenn er schon lange wartet.</summary>
    public bool Pending(Guid agent, string? job) => job is not null && Of(agent).Any(j => j.Id == job && Open(j));

    /// <summary>Wartender oder laufender Eintrag zu einem Paket („winget:Mozilla.Firefox“) oder zu einem Eintrag aus der Software-Liste.</summary>
    public InstallJobDto? For(Guid agent, string action, string key)
        => Of(agent).FirstOrDefault(j => Open(j) && (j.Op is "appuninstall" or "uninstall") == (action == InstallActions.Uninstall) && j.Items?.Contains(key, StringComparer.OrdinalIgnoreCase) == true);

    /// <summary>„Wartet, Platz 2“ oder „Läuft“.</summary>
    public static string Text(InstallJobDto job) => job.Wait is { Length: > 0 } why ? $"Wartet. {why}" : job.Status == "running" ? "Läuft" : job.Place > 0 ? $"Wartet, Platz {job.Place}" : "Wartet";
}
