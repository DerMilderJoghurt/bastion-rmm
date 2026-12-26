using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Ergebnis einer Abfrage über SSH.</summary>
/// <param name="Reading">null = nicht gelesen, warum steht in <see cref="Problem"/>.</param>
/// <param name="Mark">Womit eine Meldung beginnt, damit man sieht, welcher Weg gemeint ist.</param>
/// <param name="Also">Was vorher schon über REST nicht ging.</param>
public sealed record SshOutcome(SshAnswer Answer, SshReading? Reading = null, string Mark = SshOutcome.SshMark, string? Also = null)
{
    public const string SshMark = "SSH: ";
    /// <summary>Das Gerät hat sich gemeldet, auch wenn die Anmeldung nicht ging.</summary>
    public bool Present => Answer.State is SshStates.Ok or SshStates.HostKey or SshStates.Login or SshStates.Methods;
    /// <summary>Warum nichts gelesen wurde, null = gelesen.</summary>
    public string? Problem => Reading is not null ? null : Answer.State != SshStates.Ok ? Answer.Message : Unknown;
    internal const string Unknown = "Die Anmeldung klappt, aber Bastion kennt das Betriebssystem dieses Geräts nicht.";
}

/// <summary>Liest ein Netzwerkgerät über SSH aus (ab 0.83.0) und erkennt beim ersten Mal, womit es läuft.</summary>
public sealed class SshReader(SshRunner runner, TimeProvider time)
{
    /// <summary>Ein Befehl, den jede Shell kennt. Manche Switches beenden nach einem einzelnen Befehl die Verbindung.</summary>
    private static readonly IReadOnlyList<SshStep> ShellProbe = [SshStep.Run("uname -a", 10, 4096, mayDrop: true)];
    /// <summary>Versionsbefehle der üblichen Hersteller. Was ein Gerät nicht kennt, beantwortet es mit einer Fehlermeldung.</summary>
    private static readonly IReadOnlyList<SshStep> TerminalProbe = [SshStep.Run("show version", 15, 32768), SshStep.Run("display version", 10, 32768), SshStep.Run("get system status", 10, 32768)];

    /// <summary>Liest ein gespeichertes Gerät.</summary>
    public Task<SshOutcome> ReadAsync(NetworkDeviceEntity device, CancellationToken ct)
        => ReadAsync((steps, terminal) => runner.RunAsync(device, steps, ct, terminal), SshSystems.Find(device.SshSystem), SshSystems.Find(NetworkDeviceData.Parse(device.DataJson)?.Ssh?.System));

    /// <summary>Liest mit den Eingaben aus dem Dialog, ohne etwas zu speichern.</summary>
    public Task<SshOutcome> TestAsync(Guid agent, string host, SshAccess access, string? system, CancellationToken ct)
        => ReadAsync((steps, terminal) => runner.AskAsync(agent, new(host, access, steps, terminal), ct), SshSystems.Find(system), null);

    private async Task<SshOutcome> ReadAsync(Func<IReadOnlyList<SshStep>, bool, Task<SshAnswer>> run, SshSystem? chosen, SshSystem? known)
    {
        if ((chosen ?? known) is { } system)
        {
            var answer = await run(system.Steps, system.Terminal);
            var outcome = Evaluate(system, answer);
            // Nach einem Wechsel des Geräts oder der Firmware noch einmal nachsehen, was es ist.
            if (chosen is not null || outcome.Reading is not null || answer.State != SshStates.Ok) return outcome;
        }
        var (found, last) = await RecognizeAsync(run);
        return found is null ? new(last) : Evaluate(found, await run(found.Steps, found.Terminal));
    }

    private SshOutcome Evaluate(SshSystem system, SshAnswer answer) => new(answer, answer.State == SshStates.Ok || answer.State == SshStates.Failed && answer.Results.Count > 0 ? system.Read(answer.Results, time.GetUtcNow()) : null);

    private static async Task<(SshSystem? System, SshAnswer Last)> RecognizeAsync(Func<IReadOnlyList<SshStep>, bool, Task<SshAnswer>> run)
    {
        var answer = await run(ShellProbe, false);
        // Ohne Anmeldung hilft auch das Terminal nicht.
        if (answer.State is not (SshStates.Ok or SshStates.Failed)) return (null, answer);
        if (answer.Software is { } software && SshSystems.All.FirstOrDefault(s => s.KnowsSoftware(software)) is { } byName) return (byName, answer);
        if (Match(answer) is { } shell) return (shell, answer);
        var terminal = await run(TerminalProbe, true);
        return (Match(terminal), terminal.State == SshStates.Ok ? terminal : answer.State == SshStates.Ok ? answer : terminal);
    }

    private static SshSystem? Match(SshAnswer answer)
    {
        var text = string.Join('\n', answer.Results.Select(r => r.Output).Prepend(answer.Banner ?? ""));
        return SshSystems.All.FirstOrDefault(s => s.Recognizes(text));
    }
}
