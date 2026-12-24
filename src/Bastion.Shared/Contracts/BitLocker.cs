using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Ein Laufwerk aus Sicht von BitLocker (ab Agent 0.54.0).</summary>
/// <param name="Protected">Schutz an; null = gesperrt oder unbekannt.</param>
/// <param name="Method">Verfahren, leer = nicht verschlüsselt, null = unbekannt.</param>
/// <param name="State">Siehe <see cref="BitLockerStates"/> (ab Agent 0.55.0).</param>
public sealed record BitLockerVolumeDto(string Drive, string? Label, bool? Protected, string? Method, IReadOnlyList<RecoveryKeyDto> Keys, string? State = null);

public static class BitLockerStates
{
    public const string Off = "off", On = "on", Encrypting = "encrypting", Decrypting = "decrypting", Locked = "locked";
    /// <summary>Verschlüsselt, der Schutz ist vorübergehend angehalten.</summary>
    public const string Suspended = "suspended";
    /// <summary>Von Windows vorab verschlüsselt, aber noch ohne Schlüsselschutz.</summary>
    public const string Waiting = "waiting";
    /// <summary>Noch nicht verschlüsselt, Hardwaretest beim nächsten Neustart.</summary>
    public const string TestPending = "testpending";
    public const string EncryptPaused = "encryptpaused", DecryptPaused = "decryptpaused";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Off, On, Encrypting, Decrypting, Locked, Suspended, Waiting, TestPending, EncryptPaused, DecryptPaused };
}

/// <summary>Warum das Gerät keine Laufwerke nennt (ab Agent 0.76.0).</summary>
/// <param name="Kind">feature: auf dem Server fehlt das Feature, unavailable: dieses Windows bringt BitLocker nicht mit, error: Auslesen fehlgeschlagen.</param>
/// <param name="Text">Bei error die Meldung von Windows.</param>
public sealed record BitLockerIssueDto(string Kind, string? Text = null)
{
    public const string Feature = "feature", Unavailable = "unavailable", Error = "error";
}

/// <summary>Antwort auf <see cref="AgentActions.BitLockerStatus"/> (ab Agent 0.55.0). Enthält nie einen Schlüssel.</summary>
/// <param name="Issue">Warum es BitLocker auf dem Gerät nicht gibt; dann ist die Liste leer.</param>
/// <param name="Home">Windows Home (ab Agent 0.76.0): Microsoft bietet BitLocker dort nicht offiziell an, Bastion versucht es trotzdem.</param>
/// <param name="Reason">Siehe <see cref="BitLockerIssueDto"/>.</param>
public sealed record BitLockerStatusDto(string? Issue, IReadOnlyList<BitLockerDriveDto> Drives, bool Home = false, string? Reason = null);

/// <param name="Kind">os, data oder removable.</param>
/// <param name="Percent">Verschlüsselter Anteil.</param>
/// <param name="Restarts">Bei angehaltenem Schutz: Neustarts bis zum Fortsetzen, 0 = bis jemand fortsetzt, null = unbekannt.</param>
/// <param name="EncryptIssue">Was dem Einschalten im Weg steht.</param>
/// <param name="DecryptIssue">Was dem Entschlüsseln im Weg steht.</param>
/// <param name="StoredUnlockKeys">Auf dem Systemlaufwerk liegen noch Entsperrschlüssel von Laufwerken, die gerade fehlen.</param>
/// <param name="Notice">Hinweis, z. B. auf einen fehlgeschlagenen Hardwaretest.</param>
public sealed record BitLockerDriveDto(string Drive, string? Label, string Kind, string State, int Percent, string? Method, int? Restarts = null,
    bool AutoUnlock = false, string? EncryptIssue = null, string? DecryptIssue = null, bool StoredUnlockKeys = false, string? Notice = null);

/// <summary>Antwort auf „prepare“. Der Server speichert den Schlüssel, bevor er die Verschlüsselung startet.</summary>
/// <param name="Created">Der Schlüssel wurde eben erst angelegt und lässt sich gefahrlos zurücknehmen.</param>
public sealed record BitLockerPreparedDto(RecoveryKeyDto Key, bool Created);

/// <summary>Wiederherstellungsschlüssel. <see cref="ToString"/> verrät ihn nicht, damit er in keinem Log landet.</summary>
public sealed partial record RecoveryKeyDto(string Id, string Key)
{
    public override string ToString() => $"RecoveryKeyDto {{ Id = {Id} }}";

    /// <summary>Acht Blöcke zu sechs Ziffern und eine GUID als Kennung.</summary>
    public static bool IsValid(string? id, string? key) => Guid.TryParse(id, out _) && key is not null && Pattern().IsMatch(key);

    [GeneratedRegex(@"^\d{6}(-\d{6}){7}\z")] private static partial Regex Pattern();
}
