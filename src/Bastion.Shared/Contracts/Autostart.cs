using System.Text.Json;

namespace Bastion.Shared.Contracts;

/// <summary>Was auf einem Gerät von selbst startet: Autostart und geplante Aufgaben (ab Agent 0.71.0).</summary>
/// <param name="Notes">Was sich nicht lesen ließ, mit Grund.</param>
/// <param name="More">Einträge, die wegen der Menge fehlen.</param>
public sealed record AutostartDto(IReadOnlyList<AutostartEntryDto> Items, IReadOnlyList<string>? Notes = null, int More = 0)
{
    public const int MaxItems = 2000;

    public string Pack() => Packed.Write(this);
    public string ToJson() => JsonSerializer.Serialize(this, Packed.Json);

    public static AutostartDto? Unpack(string? text) => Valid(Packed.Read<AutostartDto>(text));

    public static AutostartDto? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : Valid(JsonSerializer.Deserialize<AutostartDto>(json, Packed.Json)); }
        catch (JsonException) { return null; }
    }

    private static AutostartDto? Valid(AutostartDto? a) => a is { Items: not null } && a.Items.All(i => i is { Id: not null, Name: not null, Type: not null }) ? a : null;
}

/// <param name="Id">Kennung am Gerät. Nur Einträge aus dem aktuellen Stand lassen sich damit ändern.</param>
/// <param name="Task">Läuft nach einem Zeitplan oder bei einem Ereignis. Sonst startet der Eintrag mit dem System oder bei der Anmeldung.</param>
/// <param name="Type">run, runonce, policy, folder, task (Windows), timer, cron, crondir, desktop (Linux), agent, daemon (Mac).</param>
/// <param name="User">Benutzer, bei dem oder als der es startet, null = alle bzw. das System.</param>
/// <param name="Location">Registrierungsschlüssel, Ordner oder Datei, in der der Eintrag steht.</param>
/// <param name="Schedule">Zeitplan als Text, z. B. „Täglich um 03:00“.</param>
/// <param name="Failed">Der letzte Lauf endete mit einem Fehler, <paramref name="Result"/> nennt ihn.</param>
/// <param name="System">Gehört zum Betriebssystem.</param>
/// <param name="CanToggle">Lässt sich ein- und ausschalten.</param>
/// <param name="CanRun">Lässt sich von Hand starten.</param>
/// <param name="CanDelete">Lässt sich löschen (ab 0.72.0).</param>
/// <param name="CanEdit">Lässt sich bearbeiten (ab 0.72.0), siehe <see cref="TaskPlanDto"/>.</param>
/// <param name="Note">Warum etwas nicht geht.</param>
public sealed record AutostartEntryDto(string Id, bool Task, string Type, string Name, bool Enabled, string? Command = null, string? User = null,
    string? Location = null, string? Schedule = null, DateTimeOffset? Next = null, DateTimeOffset? Last = null, string? Result = null, bool Failed = false,
    bool Running = false, bool System = false, bool CanToggle = false, bool CanRun = false, string? Note = null, string? Description = null,
    bool CanDelete = false, bool CanEdit = false);
